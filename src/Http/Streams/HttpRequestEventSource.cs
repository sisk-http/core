// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpRequestEventSource.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections.Concurrent;
using System.Text;
using Sisk.Core.Http.Engine;

namespace Sisk.Core.Http.Streams {
    /// <summary>
    /// An <see cref="HttpRequestEventSource"/> instance opens a persistent connection to the request, which sends events in text/event-stream format.
    /// </summary>
    public sealed class HttpRequestEventSource : IDisposable {

        readonly TaskCompletionSource sseTerminationSource = new ();
        readonly HttpStreamPingPolicy pingPolicy;
        readonly HttpServerEngineContextResponse res;
        readonly HttpRequest reqObj;
        readonly HttpServer hostServer;
        readonly object disposeLock = new ();
        int length;

        readonly SemaphoreSlim flushLock = new ( 1, 1 );
        internal ConcurrentQueue<string> sendQueue = new ConcurrentQueue<string> ();
        internal bool hasSentData;
        private bool hasFlushed;

        // 
        // isClosed determines if this instance has some connection or not
        // isDisposed determines if this object was removed from their collection but wasnt collected by gc yet
        //

        private bool isClosed;
        private bool isDisposed;

        /// <summary>
        /// Gets the <see cref="HttpStreamPingPolicy"/> for this HTTP event source connection.
        /// </summary>
        public HttpStreamPingPolicy PingPolicy { get => pingPolicy; }

        /// <summary>
        /// Gets the <see cref="Http.HttpRequest"/> object which created this Event Source instance.
        /// </summary>
        public HttpRequest HttpRequest => reqObj;

        /// <summary>
        /// Gets an integer indicating the total bytes sent by this instance to the client.
        /// </summary>
        public int SentContentLength { get => length; }

        /// <summary>
        /// Gets an unique identifier label to this EventStream connection, useful for finding this connection's reference later.
        /// </summary>
        public string? Identifier { get; private set; }

        /// <summary>
        /// Gets an boolean indicating if this connection is open and this instance can send messages.
        /// </summary>
        public bool IsActive { get => !isClosed && !isDisposed; }

        internal HttpRequestEventSource ( string? identifier, HttpServerEngineContextResponse res, HttpServerEngineContextRequest req, HttpRequest host ) {
            this.res = res ?? throw new ArgumentNullException ( nameof ( res ) );
            Identifier = identifier;
            hostServer = host.baseServer;
            reqObj = host;
            pingPolicy = new HttpStreamPingPolicy ( this );

            hostServer._eventCollection.RegisterEventSource ( this );

            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): see HttpResponseStreamManager —
            // SSE headers are flushed during the handler (first Send/Flush), before
            // HttpServer Step 4, and on Cadente accessing OutputStream prepares the
            // Connection header, so decide KeepAlive before any OutputStream use.
            if (HttpServer.ShouldCloseForUnreadExpectBody ( host )) {
                res.KeepAlive = false;
            }

            res.SendChunked = true;
            res.AppendHeader ( HttpKnownHeaderNames.CacheControl, "no-store, no-cache" );
            res.AppendHeader ( HttpKnownHeaderNames.ContentType, "text/event-stream; charset=utf-8" );
            if (host.baseServer.ServerConfiguration.SendSiskHeader)
                res.AppendHeader ( HttpKnownHeaderNames.XPoweredBy, HttpServer.PoweredBy );

            if (host.Context.MatchedRoute?.UseCors == true)
                HttpServer.SetCorsHeaders ( req, host.Context.ListeningHost?.CrossOriginResourceSharingPolicy, res );
        }

        /// <summary>
        /// Configures the ping policy for this instance of HTTP Event Source.
        /// </summary>
        /// <param name="act">The method that runs on the ping policy for this HTTP Event Source.</param>
        public void WithPing ( Action<HttpStreamPingPolicy> act ) {
            act ( pingPolicy );
        }

        /// <summary>
        /// Sends an header to the streaming context.
        /// </summary>
        /// <param name="name">The header name.</param>
        /// <param name="value">The header value.</param>
        public void AppendHeader ( string name, string value ) {
            if (hasSentData) {
                throw new InvalidOperationException ( SR.Httpserver_Commons_HeaderAfterContents );
            }
            res.AppendHeader ( name, value );
        }

        /// <summary>
        /// Sends an event to the client over the HTTP connection.
        /// </summary>
        /// <param name="data">The data to be sent as part of the event.</param>
        /// <param name="fieldName">The field name for the event data. Defaults to "data".</param>
        /// <returns>True if the event was sent successfully, false otherwise.</returns>
        public bool Send ( string? data, string fieldName = "data" ) {

            ArgumentNullException.ThrowIfNull ( fieldName, nameof ( fieldName ) );

            if (!IsActive) {
                return false;
            }
            hasSentData = true;
            sendQueue.Enqueue ( $"{fieldName}: {data}\n\n" );
            Flush ();
            return IsActive;
        }

        /// <summary>
        /// Asynchronously sends an event to the client over the HTTP connection.
        /// </summary>
        /// <param name="data">The data to be sent as part of the event.</param>
        /// <param name="fieldName">The field name for the event data. Defaults to "data".</param>
        /// <returns>A <see cref="ValueTask{TResult}"/> that represents the asynchronous operation. The result is true if the event was sent successfully, false otherwise.</returns>
        public async ValueTask<bool> SendAsync ( string? data, string fieldName = "data" ) {

            ArgumentNullException.ThrowIfNull ( fieldName, nameof ( fieldName ) );

            if (!IsActive) {
                return false;
            }
            hasSentData = true;
            sendQueue.Enqueue ( $"{fieldName}: {data}\n\n" );
            await FlushAsync ();
            return IsActive;
        }

        /// <summary>
        /// Keeps the event source alive indefinitely.
        /// </summary>
        [Obsolete ( "This method is deprecated. Use WaitForFail or WaitForFailAsync instead." )]
        public void KeepAlive () => WaitForFail ( TimeSpan.MaxValue );

        /// <summary>
        /// Waits for the event source to fail or reach the specified idle tolerance.
        /// </summary>
        /// <param name="maximumIdleTolerance">The maximum time to wait before considering the event source failed.</param>
        public void WaitForFail ( TimeSpan maximumIdleTolerance ) => WaitForFailAsync ( maximumIdleTolerance ).GetAwaiter ().GetResult ();

        /// <summary>
        /// Asynchronously waits for the event source to fail or reach the specified idle tolerance.
        /// </summary>
        /// <param name="maximumIdleTolerance">The maximum time to wait before considering the event source failed.</param>
        /// <returns>A task that completes when the event source fails or the idle tolerance is reached.</returns>
        public async Task WaitForFailAsync ( TimeSpan maximumIdleTolerance ) {
            if (!IsActive) {
                throw new InvalidOperationException ( SR.HttpRequestEventSource_KeepAliveDisposed );
            }

            // WaitAsync cancels only this wait when the timeout elapses; the shared
            // termination task completes only on real termination (Dispose/failure).
            // 2026-12-31: cancelling the shared TCS here poisoned every other waiter.
            using CancellationTokenSource timeoutSource = new CancellationTokenSource ( maximumIdleTolerance );
            await sseTerminationSource.Task.WaitAsync ( timeoutSource.Token ).ConfigureAwait ( false );
        }

        /// <summary>
        /// Asynchronously waits for the event source to fail or be canceled.
        /// </summary>
        /// <param name="cancellation">A token to cancel the wait operation.</param>
        /// <returns>A task that completes when the event source fails or is canceled.</returns>
        public async Task WaitForFailAsync ( CancellationToken cancellation ) {
            if (!IsActive) {
                throw new InvalidOperationException ( SR.HttpRequestEventSource_KeepAliveDisposed );
            }

            // WaitAsync cancels only this wait; cancelling the caller's token must not
            // cancel the shared termination task observed by other waiters.
            await sseTerminationSource.Task.WaitAsync ( cancellation ).ConfigureAwait ( false );
        }

        /// <summary>
        /// Closes the event listener and it's connection.
        /// </summary>
        public HttpResponse Close () {
            if (!isClosed) {
                isClosed = true;
                Flush ();
                Dispose ();
            }
            return new HttpResponse ( HttpResponse.HTTPRESPONSE_SERVER_CLOSE ) {
                CalculedLength = length
            };
        }

        /// <summary>
        /// Asynchronously closes the event listener and its connection.
        /// </summary>
        /// <returns>An <see cref="HttpResponse"/> indicating the server close response.</returns>
        public async Task<HttpResponse> CloseAsync () {
            if (!isClosed) {
                isClosed = true;
                await FlushAsync ().ConfigureAwait ( false );
                Dispose ();
            }
            return new HttpResponse ( HttpResponse.HTTPRESPONSE_SERVER_CLOSE ) {
                CalculedLength = length
            };
        }

        /// <summary>
        /// Cancels the sending queue from sending pending messages and clears the queue.
        /// </summary>
        public void Cancel () {
            sendQueue.Clear ();
        }

        internal void Flush () {
            bool disposeOnFailure = false;

            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): streaming headers are flushed
            // during the handler, before HttpServer Step 4, so an unread Expect body must
            // set KeepAlive=false before the first write/flush reaches the engine.
            // hasSentData cannot gate this: Send/SendAsync set it before calling Flush.
            if (!hasFlushed
                && HttpServer.ShouldCloseForUnreadExpectBody ( reqObj )) {
                res.KeepAlive = false;
            }
            hasFlushed = true;

            flushLock.Wait ();
            try {
                while (sendQueue.TryDequeue ( out string? item )) {
                    if (item is null)
                        continue;

                    byte [] itemBytes = Encoding.UTF8.GetBytes ( item );
                    res.OutputStream.Write ( itemBytes );
                    length += itemBytes.Length;
                }

                res.OutputStream.Flush ();
            }
            catch (Exception) {
                disposeOnFailure = true;
            }
            finally {
                flushLock.Release ();
            }

            if (disposeOnFailure) {
                Dispose ();
            }
        }

        internal async ValueTask FlushAsync () {
            bool disposeOnFailure = false;

            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): see Flush — apply the unread
            // Expect close decision before the first write/flush reaches the engine.
            if (!hasFlushed
                && HttpServer.ShouldCloseForUnreadExpectBody ( reqObj )) {
                res.KeepAlive = false;
            }
            hasFlushed = true;

            await flushLock.WaitAsync ();
            try {
                while (sendQueue.TryDequeue ( out string? item )) {
                    if (item is null)
                        continue;

                    byte [] itemBytes = Encoding.UTF8.GetBytes ( item );
                    await res.OutputStream.WriteAsync ( itemBytes );
                    length += itemBytes.Length;
                }

                await res.OutputStream.FlushAsync ().ConfigureAwait ( false );
            }
            catch (Exception) {
                disposeOnFailure = true;
            }
            finally {
                flushLock.Release ();
            }

            if (disposeOnFailure) {
                Dispose ();
            }
        }

        /// <summary>
        /// Releases the used resources of this class instance.
        /// </summary>
        public void Dispose () {
            GC.SuppressFinalize ( this );

            lock (disposeLock) {
                if (isDisposed)
                    return;

                isClosed = true;
                isDisposed = true;
                pingPolicy.Dispose ();
                sendQueue.Clear ();
            }

            sseTerminationSource.TrySetResult ();
            hostServer._eventCollection.UnregisterEventSource ( this );
        }
    }
}