// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpConnection.cs
// Repository:  https://github.com/sisk-http/core

using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using Sisk.Cadente.HttpSerializer;
using Sisk.Cadente.Streams;
using Sisk.Core.Http;

namespace Sisk.Cadente;

sealed class HttpConnection : IDisposable, IAsyncDisposable {
    private readonly HttpHost _host;
    private readonly IPEndPoint _endpoint;
    private readonly HttpHostClient _client;
    private bool disposedValue;
    private int headerParsingTimeout;

#if DEBUG
    public static readonly AsyncLocal<int> Id = new AsyncLocal<int> ();
#endif

    // buffer dedicated to headers
    public const int RESERVED_BUFFER_SIZE = 8 * 1024;

    internal readonly Stream networkStream;
    internal IMemoryOwner<byte> requestPool, responsePool, outputPool;

    internal static readonly HttpHeader ConnectionCloseHeader = new HttpHeader ( HttpHeaderName.Connection, "close" );
    internal static readonly HttpHeader EmptyContentLengthHeader = new HttpHeader ( HttpHeaderName.ContentLength, "0" );

    public HttpConnection ( HttpHostClient client, Stream connectionStream, HttpHost host, IPEndPoint endpoint ) {
        _client = client;
        _host = host;
        _endpoint = endpoint;
        headerParsingTimeout = (int) host.TimeoutManager.HeaderParsingTimeout.TotalMilliseconds;

        requestPool = MemoryPool<byte>.Shared.Rent ( RESERVED_BUFFER_SIZE );
        responsePool = MemoryPool<byte>.Shared.Rent ( RESERVED_BUFFER_SIZE );
        outputPool = MemoryPool<byte>.Shared.Rent ( RESERVED_BUFFER_SIZE );

        networkStream = new BufferedConnectionStream ( connectionStream, outputPool.Memory );
    }

    [MethodImpl ( MethodImplOptions.AggressiveOptimization )]
    public async Task<HttpConnectionState> HandleConnectionEventsAsync ( CancellationToken shutdownToken ) {
        bool connectionCloseRequested = false;
        int bufferedRequestLength = 0;
        using CancellationTokenSource headerReadTimeoutSource = new ();

#if DEBUG
        Id.Value = Random.Shared.Next ( 100_000, 999_999 );
#endif

        while (!disposedValue) {

            (HttpRequestBase? nextRequest, bufferedRequestLength, bool headersTooLarge) = await HttpRequestReader.TryReadHttpRequestAsync ( requestPool.Memory, bufferedRequestLength, networkStream, shutdownToken, headerParsingTimeout, headerReadTimeoutSource ).ConfigureAwait ( false );

            if (headersTooLarge) {
                await networkStream.WriteAsync ( HttpResponseSerializer.GetRawMessage ( SR.HttpConnection_RequestHeaderFieldsTooLarge, 431, "Request Header Fields Too Large" ), shutdownToken ).ConfigureAwait ( false );
                await networkStream.FlushAsync ( shutdownToken ).ConfigureAwait ( false );
            }

            if (nextRequest is null) {
                Logger.LogInformation ( $"TryReadHttpRequestAsync returned no request" );
                return HttpConnectionState.ConnectionClosed;
            }

            HttpHostContext managedSession = new HttpHostContext ( _host, this, nextRequest, _client );
            await _host.InvokeContextCreated ( managedSession ).ConfigureAwait ( false );

            if (managedSession.IsAborted) {
                managedSession.Request._readingStream?.Dispose ();
                return HttpConnectionState.ConnectionClosed;
            }

            Logger.LogInformation ( $"HTTP {managedSession.Request.Method} {managedSession.Request.Path} Headers={managedSession.Request.Headers.Count} ConLength={managedSession.Request.ContentLength}" );

            bool skipBodyDrain = managedSession.ShouldSkipRequestBodyDrain;

            if (skipBodyDrain) {
                managedSession.KeepAlive = false;
            }

            if (managedSession.ShouldCloseConnection) {
                connectionCloseRequested = true;
                managedSession.PrepareResponseConnectionHeader ();
            }

            if (!managedSession.ResponseHeadersAlreadySent) {
                managedSession.Response.Headers.Set ( EmptyContentLengthHeader );

                await managedSession.WriteHttpResponseHeadersAsync ();
            }
            else {
                await managedSession.WritePendingResponseHeadersAsync ( shutdownToken ).ConfigureAwait ( false );
            }

            if (networkStream is SslStream) {
                await networkStream.FlushAsync ().ConfigureAwait ( false );
            }

            if (!skipBodyDrain && (nextRequest.IsChunked || nextRequest.ContentLength > 0)) {
                EndableStream? requestStream = managedSession.Request._readingStream;

                if (requestStream is null) {
                    // content was not read, we need to drain it
                    requestStream = managedSession.Request.GetRequestStreamCore ( sendExpectation: false ) as EndableStream;
                }
                if (requestStream is null) {
                    // couldn't get request stream, already drained. This should not occur; treat as error.
                    Logger.LogInformation ( $"{SR.HttpConnection_UnexpectedDrainedBody}" );
                    return HttpConnectionState.ConnectionClosed;
                }
                else if (!requestStream.IsEnded) {
                    using var ct = new CancellationTokenSource ( _host.TimeoutManager.BodyDrainTimeout );

                    if (!await requestStream.DrainAsync ( ct.Token )) {
                        // drain timed out, close connection
                        Logger.LogInformation ( $"body drained: closed on ct" );
                        return HttpConnectionState.ConnectionClosed;
                    }

                    Logger.LogInformation ( $"body drained: ended" );
                }
            }

            int consumedBufferedBodyLength = managedSession.Request._requestStream?.ConsumedBufferedBytes ?? 0;
            managedSession.Request._readingStream?.Dispose ();

            if (connectionCloseRequested) {
                break;
            }

            int consumedRequestLength = nextRequest.HeaderLength + consumedBufferedBodyLength;
            int remainingRequestLength = bufferedRequestLength - consumedRequestLength;
            if (remainingRequestLength > 0) {
                requestPool.Memory.Span.Slice ( consumedRequestLength, remainingRequestLength ).CopyTo ( requestPool.Memory.Span );
            }
            bufferedRequestLength = remainingRequestLength;
        }

        await networkStream.FlushAsync ( shutdownToken ).ConfigureAwait ( false );
        return HttpConnectionState.ConnectionClosed;
    }

    private void Dispose ( bool disposing ) {
        if (!disposedValue) {
            if (disposing) {
                networkStream.Dispose ();
                requestPool.Dispose ();
                responsePool.Dispose ();
                outputPool.Dispose ();
            }

            disposedValue = true;
        }
    }

    public void Dispose () {
        Dispose ( disposing: true );
        GC.SuppressFinalize ( this );
    }

    public async ValueTask DisposeAsync () {
        await networkStream.DisposeAsync ().ConfigureAwait ( false );
        requestPool.Dispose ();
        responsePool.Dispose ();
        outputPool.Dispose ();
        disposedValue = true;
    }
}
