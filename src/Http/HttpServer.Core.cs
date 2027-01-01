// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpServer.Core.cs
// Repository:  https://github.com/sisk-http/core

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sisk.Core.Entity;
using Sisk.Core.Http.Engine;
using Sisk.Core.Internal;
using Sisk.Core.Routing;

namespace Sisk.Core.Http;

public partial class HttpServer {

    // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): the Expect header is a comma-separated
    // list (the header indexer joins repeated fields with ", "), so match the
    // 100-continue token instead of a substring: "foo100-continue" or "100-continuex"
    // must not be treated as an expectation.
    private static bool HasExpect100Continue ( HttpRequest request ) {
        string? expect = request.Headers.Expect;
        if (string.IsNullOrWhiteSpace ( expect )) {
            return false;
        }

        foreach (string token in expect.Split ( ',' )) {
            if (string.Equals ( token.Trim (), "100-continue", StringComparison.OrdinalIgnoreCase )) {
                return true;
            }
        }

        return false;
    }

    // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): RFC 9110 §10.1.1 — a server that
    // responds with a final status before reading the entire request body SHOULD send
    // Connection: close. ContentLength != 0 also covers chunked bodies (-1). When the
    // handler did start reading (even partially), the remainder is drained and the
    // connection stays alive, so IsRequestBodyReadStarted keeps it open. WebSocket
    // upgrades are excluded: streamingEntity holding an HttpWebSocket is a hijacked
    // upgrade, not a streaming HTTP response whose headers were already flushed.
    // Internal so the streaming response paths (HttpResponseStreamManager,
    // HttpRequestEventSource) can apply the same decision before their first write,
    // while the headers can still carry Connection: close.
    internal static bool ShouldCloseForUnreadExpectBody ( HttpRequest? request ) {
        return request is not null
            && request.streamingEntity is not Sisk.Core.Http.Streams.HttpWebSocket
            && HasExpect100Continue ( request )
            && request.ContentLength != 0
            && !request.IsRequestBodyReadStarted;
    }

    internal static void ApplyHttpContentHeaders ( HttpServerEngineContextResponse response, HttpContentHeaders contentHeaders ) {
        // content-length is applied outside this method
        // do not include that here

        // is faster to count if any headers had been defined into HttpListenerResponse
        // before iterating them

        Span<string> definedHeaders;
        if (response.Headers.Count > 0) {
            definedHeaders = response.Headers.DefinedHeaderNames;
        }
        else {
            definedHeaders = Span<string>.Empty;
        }

        var headerComparer = StringComparer.OrdinalIgnoreCase;

        if (contentHeaders.ContentType?.ToString () is { } ContentType
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentType, headerComparer ))
            response.ContentType = ContentType;

        if (contentHeaders.ContentRange?.ToString () is { } ContentRange
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentRange, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.ContentRange, ContentRange );

        if (contentHeaders.ContentMD5 is { } ContentMD5
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentMD5, headerComparer )) // rfc1864#section-2
            response.AppendHeader ( HttpKnownHeaderNames.ContentMD5, Convert.ToBase64String ( ContentMD5 ) );

        if (contentHeaders.ContentLocation?.ToString () is { } ContentLocation
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentLocation, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.ContentLocation, ContentLocation );

        if (contentHeaders.ContentDisposition?.ToString () is { } ContentDisposition
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentDisposition, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.ContentDisposition, ContentDisposition );

        if (contentHeaders.LastModified is { } LastModified
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.LastModified, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.LastModified, LastModified.ToUniversalTime ().ToString ( "dddd, dd MMMM yyyy HH:mm:ss 'GMT'", formatProvider: null ) );

        if (contentHeaders.Expires is { } Expires
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.Expires, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.Expires, Expires.ToUniversalTime ().ToString ( "dddd, dd MMMM yyyy HH:mm:ss 'GMT'", formatProvider: null ) );

        if (contentHeaders.ContentLanguage.Count > 0
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentLanguage, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.ContentLanguage, string.Join ( ", ", contentHeaders.ContentLanguage ) );

        if (contentHeaders.ContentEncoding.Count > 0
            && !SpanHelpers.Contains ( definedHeaders, HttpKnownHeaderNames.ContentEncoding, headerComparer ))
            response.AppendHeader ( HttpKnownHeaderNames.ContentEncoding, string.Join ( ", ", contentHeaders.ContentEncoding ) );
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    internal static void SetCorsHeaders ( HttpServerEngineContextRequest baseRequest, CrossOriginResourceSharingHeaders? cors, HttpServerEngineContextResponse baseResponse ) {
        if (cors is null)
            return;

        if (cors.AllowHeaders.Length > 0) {
            if (cors.AllowHeaders [ 0 ] == CrossOriginResourceSharingHeaders.AutoFromRequestHeaders) {
                string requestHeaders =
                    baseRequest.Headers [ HttpKnownHeaderNames.AccessControlRequestHeaders ] ??
                    string.Join ( ", ", baseRequest.Headers.AllKeys.Where ( x => !string.IsNullOrEmpty ( x ) ).Distinct ( StringComparer.OrdinalIgnoreCase ) );
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowHeaders, requestHeaders );
            }
            else {
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowHeaders, string.Join ( ", ", cors.AllowHeaders ) );
            }
        }

        if (cors.AllowMethods.Length > 0) {
            if (cors.AllowMethods [ 0 ] == CrossOriginResourceSharingHeaders.AutoFromRequestMethod) {
                string requestMethod = baseRequest.Headers [ HttpKnownHeaderNames.AccessControlRequestMethod ] ?? baseRequest.HttpMethod;
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowMethods, requestMethod.ToUpperInvariant () );
            }
            else {
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowMethods, string.Join ( ", ", cors.AllowMethods ) );
            }
        }

        if (cors.AllowOrigin is { } allowOriginValue) {

            if (allowOriginValue == CrossOriginResourceSharingHeaders.AutoAllowOrigin) {
                baseResponse.Headers.AppendHeader ( HttpKnownHeaderNames.Vary, HttpKnownHeaderNames.Origin );

                string? requestOrigin = baseRequest.Headers [ HttpKnownHeaderNames.Origin ];
                if (requestOrigin != null)
                    baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowOrigin, requestOrigin );
            }
            else {
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowOrigin, cors.AllowOrigin );
            }
        }
        else if (cors.AllowOrigins?.Length > 0) {
            string? origin = baseRequest.Headers [ HttpKnownHeaderNames.Origin ];
            baseResponse.Headers.AppendHeader ( HttpKnownHeaderNames.Vary, HttpKnownHeaderNames.Origin );

            if (origin is not null) {
                for (int i = 0; i < cors.AllowOrigins.Length; i++) {
                    string definedOrigin = cors.AllowOrigins [ i ];
                    if (string.Equals ( definedOrigin, origin, StringComparison.OrdinalIgnoreCase )) {
                        baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowOrigin, origin );
                        break;
                    }
                }
            }
        }

        if (cors.AllowCredentials == true)
            baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlAllowCredentials, "true" );

        if (cors.ExposeHeaders.Length > 0)
            baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlExposeHeaders, string.Join ( ", ", cors.ExposeHeaders ) );

        if (cors.MaxAge > TimeSpan.Zero)
            baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.AccessControlMaxAge, cors.MaxAge.TotalSeconds.ToString ( provider: null ) );
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    private bool MethodAllowResponseContent ( string method ) {
        return method != "HEAD" && method != "OPTIONS" && method != "CONNECT";
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    private void UnbindRouters () {
        for (int i = 0; i < ServerConfiguration.ListeningHosts.Count; i++) {
            var lh = ServerConfiguration.ListeningHosts [ i ];
            if (lh.Router is { } router && ReferenceEquals ( this, router.parentServer )) {
                router.FreeHttpServer ();
            }
        }
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    private void BindRouters () {
        for (int i = 0; i < ServerConfiguration.ListeningHosts.Count; i++) {
            var lh = ServerConfiguration.ListeningHosts [ i ];
            if (lh.Router is { } router && router.parentServer is null) {
                router.BindServer ( this );
            }
        }
    }

    private async void BoundAsyncListenerEventLoop ( object? state ) {

        HttpServerEngine? engine = state as HttpServerEngine;
        Debug.Assert ( engine != null );
        Debug.Assert ( listenerCancellation != null );

        while (IsListening) {
            try {
                var context = await engine.GetContextAsync ( listenerCancellation!.Token ).ConfigureAwait ( false );
                ThreadPool.UnsafeQueueUserWorkItem ( ( state ) => HandleContext ( (HttpServerEngineContext) state! ), context );
            }
            catch (OperationCanceledException) when (listenerCancellation.IsCancellationRequested) {
                break;
            }
        }
    }

    private sealed record ListenerState ( HttpServerEngine Engine, CancellationToken Token );

    private void UnboundAsyncListenerCallback ( IAsyncResult result ) {
        // 2026-12-23: A pending accept can complete after Restart has replaced listenerCancellation.
        var listener = (ListenerState) result.AsyncState!;

        HttpServerEngineContext context;
        try {
            // 2026-12-30: The cancellation check and the accept rearm must be atomic with
            // Stop()'s cancellation. Otherwise this callback could be suspended after passing
            // the check while Restart() completes, and would then register a new accept carrying
            // the old cancelled state on the restarted listener; a request arriving on that
            // accept would be dropped by the check below and the client would hang until timeout.
            lock (listenerStateLock) {
                if (listener.Token.IsCancellationRequested)
                    return;

                listener.Engine.BeginGetContext ( UnboundAsyncListenerCallback, listener );
            }

            context = listener.Engine.EndGetContext ( result );
        }
        catch (InvalidOperationException) when (listener.Token.IsCancellationRequested) {
            return;
        }
        catch (HttpListenerException) when (listener.Token.IsCancellationRequested) {
            return;
        }

        // BeginGetContext may complete synchronously and run the next callback inline on this thread,
        // before this context is handled. Handling inline would make this request wait for the next one.
        ThreadPool.UnsafeQueueUserWorkItem ( ( state ) => HandleContext ( (HttpServerEngineContext) state! ), context );
    }

    /// <summary>
    /// Handles a single <see cref="HttpServerEngineContext"/> request.
    /// </summary>
    /// <param name="context">The engine context containing request and response objects.</param>
    /// <remarks>
    /// The method processes the request, performs routing, applies CORS headers,
    /// compresses content when appropriate, and writes the response back to the client.
    /// It also logs the request and response details and executes any deferred actions.
    /// </remarks>
    [MethodImpl ( MethodImplOptions.AggressiveOptimization )]
    public void HandleContext ( HttpServerEngineContext context ) {
        HttpRequest? request = null;
        HttpResponse? response = null;

        Stopwatch sw = Stopwatch.StartNew ();

        HttpServerEngineContextResponse baseResponse = context.Response;
        HttpServerEngineContextRequest baseRequest = context.Request;

        using HttpContext? srContext = new HttpContext ( this );
        bool closeStream = true;

        HttpContext? previousContext = HttpContext._context.Value;
        HttpContext._context.Value = srContext;

        var currentConfig = ServerConfiguration;
        LogStream? accessLogStream = currentConfig.AccessLogsStream;
        LogStream? errorLogStream = currentConfig.ErrorsLogsStream;

        Router.RouterExecutionResult? routerResult = null;

        HttpContent? servedContent = null;
        HttpServerExecutionResult executionResult = new HttpServerExecutionResult () {
            Context = srContext,
            Status = HttpServerExecutionStatus.NoResponse
        };

        try {

            if (currentConfig.AsyncRequestProcessing == false) {
                Monitor.Enter ( this );
            }

            #region Step 1 - DNS/Listening host matching

            // context initialization
            request = new HttpRequest ( this, context );
            srContext.Request = request;
            request.Context = srContext;

            request.remoteAddr = request.ReadRequestRemoteAddr ();

            if (currentConfig.RemoteRequestsAction == RequestListenAction.Drop && baseRequest.IsLocal == false) {
                executionResult.Status = HttpServerExecutionStatus.RemoteRequestDropped;
                baseResponse.Abort ();
                return;
            }

            string dnsSafeHost = request.Uri.Host;
            if (currentConfig.ForwardingResolver is ForwardingResolver fr) {
                try {
                    dnsSafeHost = fr.OnResolveRequestHost ( request, dnsSafeHost );
                }
                catch (Exception ex) {
                    throw new TargetInvocationException ( SR.Format ( SR.ForwardingResolverInvocationException, "request hostname", fr.GetType ().Name ), ex );
                }
            }

            dnsSafeHost ??= string.Empty;

            // detect the listening host for this listener
            ListeningHost? matchedListeningHost = _onlyListeningHost
                ?? currentConfig.ListeningHosts.GetRequestMatchingListeningHost ( dnsSafeHost, baseRequest.Url!.AbsolutePath, baseRequest.LocalEndPoint.Port );

            if (matchedListeningHost is null) {
                baseResponse.StatusCode = 400; // Bad Request
                executionResult.Status = HttpServerExecutionStatus.DnsUnknownHost;
                return;
            }
            else {
                srContext.ListeningHost = matchedListeningHost;
                request.Host = dnsSafeHost;
            }

            if (matchedListeningHost.Router is null) {
                baseResponse.StatusCode = 503; // Service Unavailable
                executionResult.Status = HttpServerExecutionStatus.ListeningHostNotReady;
                return;
            }
            else {
                srContext.Router = matchedListeningHost.Router;
                matchedListeningHost.Router.BindServer ( this );
            }

            #endregion // 27668

            #region Step 2 - Request validation

            if (currentConfig.IncludeRequestIdHeader)
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.XRequestID, request.RequestId.ToString () );
            if (currentConfig.SendSiskHeader)
                baseResponse.Headers.SetHeader ( HttpKnownHeaderNames.XPoweredBy, PoweredBy );

            long userMaxContentLength = currentConfig.MaximumContentLength;
            bool isContentLenOutsideUserBounds = userMaxContentLength > 0 && request.ContentLength > userMaxContentLength;

            if (isContentLenOutsideUserBounds) {
                executionResult.Status = HttpServerExecutionStatus.ContentTooLarge;
                baseResponse.StatusCode = 413;

                // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): with Expect: 100-continue the
                // client is waiting for an interim response and has not sent the body.
                // Answering with the final 413 without reading the body must close the
                // connection; the finally block applies ShouldCloseForUnreadExpectBody
                // before Close(), covering this early return as well.
                return;
            }

            // 2026-12-31: the Default engine (HttpListenerAbstractEngine) only sends
            // 100 Continue when the Expect field is exactly "100-continue": on Windows
            // that host is HTTP.sys, on Linux the managed HttpListener, which may treat
            // Expect lists and duplicates differently (the regression tests tolerate
            // 100+200 for exact duplicate headers on Linux). With a list, duplicate
            // headers, unknown member or parameters, HTTP.sys waits for the request body
            // without sending 100 or a final response, violating RFC 9110 §10.1.1 (MUST
            // NOT wait for content before sending 100 Continue). The 417 check below
            // applies to unsupported Expect values on both Default hosts. Respond 417
            // before routing; the client can retry without Expect. The definitive fix is
            // the host accepting Expect lists; this workaround can be removed when that
            // happens. Cadente handles Expect lists and is unaffected.
            if (currentConfig.Engine is HttpListenerAbstractEngine
                && HasUnsupportedDefaultExpect ( request.Headers.Expect )) {
                executionResult.Status = HttpServerExecutionStatus.MalformedRequest;
                baseResponse.StatusCode = 417;
                if (request.ContentLength != 0)
                    baseResponse.KeepAlive = false;
                return;
            }

            handler.HttpRequestOpen ( request );

            #endregion

            #region Step 3 - Routing and action

            // get response
            routerResult = matchedListeningHost.Router.Execute ( srContext );

            srContext.RouterResponse = routerResult.Response;
            executionResult.ServerException = routerResult.Exception;
            response = routerResult.Response;
            servedContent = response?.Content;

            bool routeAllowCors = routerResult.Route?.UseCors ?? true;

            if (routeAllowCors) {
                SetCorsHeaders ( baseRequest, matchedListeningHost.CrossOriginResourceSharingPolicy, baseResponse );
            }

            if (response is null || response.internalStatus == HttpResponse.HTTPRESPONSE_EMPTY) {
                baseResponse.StatusCode = 204/*NoContent*/;
                executionResult.Status = HttpServerExecutionStatus.NoResponse;
                goto finishSending;
            }
            else if (response.internalStatus == HttpResponse.HTTPRESPONSE_UNHANDLED_EXCEPTION) {
                executionResult.Status = HttpServerExecutionStatus.UncaughtExceptionThrown;
                baseResponse.StatusCode = 500/*InternalServerError*/;

                if (routerResult.Exception is not null)
                    throw routerResult.Exception;

                goto finishSending;
            }
            else if (response.internalStatus == HttpResponse.HTTPRESPONSE_CLIENT_CLOSE ||
                     response.internalStatus == HttpResponse.HTTPRESPONSE_SERVER_CLOSE) {
                executionResult.Status = HttpServerExecutionStatus.ConnectionClosed;
                goto finishSending;
            }
            else if (response.internalStatus == HttpResponse.HTTPRESPONSE_SERVER_REFUSE) {
                executionResult.Status = HttpServerExecutionStatus.ConnectionClosed;
                baseResponse.Abort ();
                goto finishSending;
            }

            baseResponse.StatusCode = response.Status.StatusCode;
            baseResponse.StatusDescription = response.Status.Description;
            baseResponse.KeepAlive = currentConfig.KeepAlive;

            #endregion

            #region Step 4 - Response computing
            bool bodyForbidden = baseResponse.StatusCode is 204 or 304;
            HttpHeaderCollection responseHeaders = response.Headers;
            responseHeaders.AddRange ( srContext.ExtraHeaders );
            responseHeaders.SetRange ( srContext.OverrideHeaders );

            for (int i = 0; i < responseHeaders.Count; i++) {
                (string, List<string>) incameHeader = responseHeaders.items [ i ];
                if (string.IsNullOrEmpty ( incameHeader.Item1 ))
                    continue;

                if (bodyForbidden &&
                    (incameHeader.Item1.Equals ( HttpKnownHeaderNames.ContentLength, StringComparison.OrdinalIgnoreCase ) ||
                     incameHeader.Item1.Equals ( HttpKnownHeaderNames.TransferEncoding, StringComparison.OrdinalIgnoreCase ))) {
                    continue;
                }

                for (int j = 0; j < incameHeader.Item2.Count; j++) {
                    if (j == 0 && srContext.OverrideHeaders.ContainsKey ( incameHeader.Item1 ))
                        baseResponse.Headers.SetHeader ( incameHeader.Item1, incameHeader.Item2 [ j ] );
                    else
                        baseResponse.Headers.AppendHeader ( incameHeader.Item1, incameHeader.Item2 [ j ] );
                }
            }

            if (!bodyForbidden && currentConfig.EnableAutomaticResponseCompression
                && servedContent is { }
                && servedContent is not CompressedContent
                && request.Headers.AcceptEncoding is { } acceptedEncodings) {

#if NET11_0_OR_GREATER
                if (acceptedEncodings.Contains ( "zstd" )) {
                    servedContent = new ZstandardContent ( servedContent );
                }
                else if (acceptedEncodings.Contains ( "br" )) {
#else
                if (acceptedEncodings.Contains ( "br" )) {
#endif
                    servedContent = new BrotliContent ( servedContent );
                }
                else if (acceptedEncodings.Contains ( "gzip" )) {
                    servedContent = new GZipContent ( servedContent );
                }
                else if (acceptedEncodings.Contains ( "deflate" )) {
                    servedContent = new DeflateContent ( servedContent );
                }
            }

            // when deferred actions are executed, they can take a considerable amount of time to complete. Even after
            // sending the response to the client, the message pool on this connection remains intermittent until all actions
            // are completed, until the pool becomes responsive again. Closing the connection forces the client to enter a new
            // message pool and prevents it from being stuck until the next message is read.
            if (!srContext._deferredActions.IsEmpty) {
                baseResponse.KeepAlive = false;
            }

            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): same RFC 9110 §10.1.1 rule as
            // the 413 path above. When the handler answered without ever starting to read
            // an Expect: 100-continue body, the client may still be waiting for 100 (or
            // sends the body only after it), so the unread body must not be treated as
            // drainable keep-alive content. If the handler did start reading (even
            // partially), the remainder is drained and keep-alive stands. The finally
            // block re-checks this for paths that skip Step 4 (early 413/400/503 returns
            // and the catch that answers 500 after a handler exception).
            if (ShouldCloseForUnreadExpectBody ( request )) {
                baseResponse.KeepAlive = false;
            }

            if (bodyForbidden || !MethodAllowResponseContent ( baseRequest.HttpMethod ) || request.streamingEntity is { }) {
                // 2026-12-28: clients do not consume a body on 204/304 (RFC 9110 §6.4.1).
                ;
            }
            else if (servedContent is ByteArrayContent barrayContent) {
                ApplyHttpContentHeaders ( baseResponse, barrayContent.Headers );
                ref byte [] contentBytes = ref ByteArrayAccessors.UnsafeGetContent ( barrayContent );
                ref int offset = ref ByteArrayAccessors.UnsafeGetOffset ( barrayContent );
                ref int count = ref ByteArrayAccessors.UnsafeGetCount ( barrayContent );

                if (response.SendChunked) {
                    baseResponse.SendChunked = true;
                }
                else {
                    baseResponse.SendChunked = false;
                    baseResponse.ContentLength64 = count;
                }

                baseResponse.OutputStream.Write ( contentBytes, offset, count );
            }
            else if (servedContent is HttpContent httpContent) {
                ApplyHttpContentHeaders ( baseResponse, httpContent.Headers );
                var httpContentStream = httpContent.ReadAsStream (); // the HttpContent.Dispose should dispose this stream

                if (httpContentStream.CanSeek && !response.SendChunked) {
                    httpContentStream.Seek ( 0, SeekOrigin.Begin );
                    baseResponse.SendChunked = false;
                    baseResponse.ContentLength64 = httpContentStream.Length;
                }
                else {
                    baseResponse.SendChunked = true;
                }

                httpContentStream.CopyTo ( baseResponse.OutputStream );
            }
#endregion

finishSending:
#region Step 5 - Close streams and send response
            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): this Close() sends the response
            // before the finally block runs, so the unread-Expect check must happen here
            // too. On the Default engine setting KeepAlive=false after Close() is too
            // late: the headers are already flushed without Connection: close.
            if (ShouldCloseForUnreadExpectBody ( request )) {
                baseResponse.KeepAlive = false;
            }

            if (srContext._deferredActions.IsEmpty) {
                baseResponse.Close ();
            }
            else {
                baseResponse.CloseAndPublish ();
            }
            closeStream = false;

            // run deferred actions
            while (srContext._deferredActions.TryDequeue ( out var dequeuedAction )) {
                var task = dequeuedAction ();
                if (!task.IsCompleted) {
                    task.GetAwaiter ().GetResult ();
                }
                else if (task.IsFaulted) {
                    // 2026-12-30: observe tasks that already completed faulted (e.g. an async
                    // lambda that throws before its first await, or Task.FromException) so the
                    // failure reaches the existing catch/log/handler.Exception path instead of
                    // surfacing only as UnobservedTaskException. Completed canceled tasks are
                    // intentionally not observed: they do not raise UnobservedTaskException.
                    task.GetAwaiter ().GetResult ();
                }
            }

            if (executionResult.Status == HttpServerExecutionStatus.NoResponse && response?.internalStatus != HttpResponse.HTTPRESPONSE_EMPTY)
                executionResult.Status = HttpServerExecutionStatus.Executed;
            #endregion
        }
        catch (ObjectDisposedException objException) {
            executionResult.Status = HttpServerExecutionStatus.ExceptionThrown;
            executionResult.ServerException = objException;
            errorLogStream = null;
        }
        catch (HttpListenerException readException) {
            // often raised when the client connection is closed during content streaming or aborted
            // it's not a real error and the server should deal with this as an client disconnect
            executionResult.Status = HttpServerExecutionStatus.ConnectionClosed;
            executionResult.ServerException = readException;
            errorLogStream = null;
        }
        catch (HttpRequestException requestException) {
            baseResponse.StatusCode = 400/*BadRequest*/;
            baseResponse.StatusDescription = HttpStatusInformation.BadRequest.Description;
            executionResult.Status = HttpServerExecutionStatus.MalformedRequest;
            executionResult.ServerException = requestException;
            errorLogStream = null;
        }
        catch (Exception ex) {
            executionResult.ServerException = ex;
            executionResult.Status = HttpServerExecutionStatus.ExceptionThrown;

            if (!currentConfig.ThrowExceptions) {
                baseResponse.StatusCode = 500/*InternalServerError*/;
                baseResponse.StatusDescription = HttpStatusInformation.InternalServerError.Description;
            }
            else {
                throw;
            }
        }
        finally {

            executionResult.ResponseSize = response?.CalculedLength ?? baseResponse.ContentLength64;
            executionResult.RequestSize = baseRequest.ContentLength64;

            // A throwing Dispose must never skip the rest of this finally (close,
            // HttpRequestClose, logging, Monitor.Exit, request.Dispose): on the
            // Default engine it would crash the process, on Cadente it would
            // drop the connection and, with AsyncRequestProcessing=false, hang
            // the server. Isolate each disposal and only log the failure.
            // (2026-12-30, SISK-DISPOSE-CONTEXT-001)
            try {
                servedContent?.Dispose ();
            }
            catch (Exception ex) {
                errorLogStream?.WriteException ( ex, SR.Httpserver_ServedContentDisposeException );
            }

            if (currentConfig.DisposeDisposableContextValues) {
                // Snapshot every bag seen during this session (including replaced ones) so values added to a
                // replaced bag after the swap are disposed too, without enumerating live dictionaries.
                // Deduplicate by reference: a handler may carry the same disposable instance into the
                // replacement bag, and non-idempotent Dispose implementations must run exactly once.
                // A throwing Dispose must not skip the remaining disposals (or the rest of this finally):
                // isolate each one and only log the failure, like the other disposals above.
                // (2026-12-30, SISK-DISPOSE-CONTEXT-001)
                var disposedValues = new HashSet<object> ( ReferenceEqualityComparer.Instance );

                foreach (var requestBag in srContext.GetAllRequestBags ()) {
                    foreach (var value in requestBag.Values.ToArray ()) {
                        if (value is not IDisposable disposableValue) {
                            continue;
                        }

                        if (!disposedValues.Add ( value )) {
                            continue;
                        }

                        try {
                            disposableValue.Dispose ();
                        }
                        catch (Exception ex) {
                            errorLogStream?.WriteException ( ex, SR.Httpserver_ContextDisposeException );
                        }
                    }
                }
            }

            if (closeStream) {
                // Close() would throw an exception if the sent payload length is greater than
                // content length, so it will force close the connection on the Abort() method
                try {
                    // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001): cover the paths that skip
                    // Step 4 (early 413/400/503 returns and the catch that answers 500 after
                    // a handler exception): an unread Expect body must close the connection
                    // instead of being consumed as the next request on a reused connection.
                    if (ShouldCloseForUnreadExpectBody ( request )) {
                        baseResponse.KeepAlive = false;
                    }

                    baseResponse.Close ();
                }
                catch (Exception) {
                    baseResponse.Abort ();
                }
            }

            executionResult.Elapsed = sw.Elapsed;

            try {
                handler.HttpRequestClose ( executionResult );

                if (executionResult.ServerException is not null) {
                    handler.Exception ( executionResult.ServerException );
                }

                LogOutput logMode;

                #region Logging
                if (routerResult?.Result == RouteMatchResult.OptionsMatched) {
                    logMode = currentConfig.OptionsLogMode;
                }
                else {
                    logMode =
                        srContext.LogMode ??
                        srContext?.MatchedRoute?.LogMode ??
                        LogOutput.Both;
                }

                bool canAccessLog = logMode.HasFlag ( LogOutput.AccessLog );
                bool canErrorLog = logMode.HasFlag ( LogOutput.ErrorLog );

                if (executionResult.ServerException is not null && canErrorLog) {
                    string entry = LogFormatter.FormatExceptionEntr ( executionResult );
                    errorLogStream?.WriteLine ( entry );
                }

                if (canAccessLog) {
                    string line = LogFormatter.FormatAccessLogEntry ( currentConfig.AccessLogsFormat, executionResult );
                    accessLogStream?.WriteLine ( line );
                }
                #endregion
            }
            catch (Exception ex) {
                // handlers and log formatting must never escape HandleContext: the engine
                // callback would crash the process or leave the connection and the lock held
                errorLogStream?.WriteException ( ex, SR.Httpserver_RequestCloseHandlingException );
            }
            finally {
                // Restore before completing waiters so an inline continuation does not observe the finished request context.
                HttpContext._context.Value = previousContext;

                if (syncCompletionSources.TryPop ( out var pendingSyncCompletionSource )) {
                    pendingSyncCompletionSource.TrySetResult ( executionResult );
                }

                if (!currentConfig.AsyncRequestProcessing) {
                    Monitor.Exit ( this );
                }

                // HttpRequest.Dispose disposes the streaming entity (SSE/WebSocket),
                // whose unregistration raises public events that user handlers may
                // throw from. Isolate it like the other disposals above: on the
                // Default engine an escaping exception crashes the process, on
                // Cadente it drops the connection after the response was sent.
                // (2026-12-30, SISK-DISPOSE-CONTEXT-001 follow-up)
                try {
                    (request as IDisposable)?.Dispose ();
                }
                catch (Exception ex) {
                    errorLogStream?.WriteException ( ex, SR.Httpserver_RequestDisposeException );
                }
            }
        }
    }

    private static bool HasUnsupportedDefaultExpect ( string? expect ) {
        if (string.IsNullOrWhiteSpace ( expect ))
            return false;
        return !expect.Trim ().Equals ( "100-continue", StringComparison.OrdinalIgnoreCase );
    }
}
