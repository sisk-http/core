// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpHostContext.cs
// Repository:  https://github.com/sisk-http/core

using System.Runtime.CompilerServices;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using Sisk.Cadente.HttpSerializer;
using Sisk.Cadente.Streams;
using Sisk.Core.Http;

namespace Sisk.Cadente;

/// <summary>
/// Represents an HTTP session that manages the request and response for a single connection.
/// </summary>
public sealed class HttpHostContext {

    private HttpHost _host;
    private HttpConnection _connection;

    internal bool ResponseHeadersAlreadySent = false;
    internal UndisposableNetworkStream? PendingResponseStream;

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    internal Task WriteHttpResponseHeadersAsync () {
        if (ResponseHeadersAlreadySent) {
            return Task.CompletedTask;
        }

        ResponseHeadersAlreadySent = true;
        PendingResponseStream = null;
        return HttpResponseSerializer.WriteHttpResponseHeadersAsync ( _connection.responsePool.Memory, _connection.networkStream, Response );
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    internal void WriteHttpResponseHeaders () {
        if (ResponseHeadersAlreadySent) {
            return;
        }

        ResponseHeadersAlreadySent = true;
        PendingResponseStream = null;
        HttpResponseSerializer.WriteHttpResponseHeaders ( _connection.responsePool.Memory, _connection.networkStream, Response );
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    internal void WriteHttpResponse ( ReadOnlySpan<byte> body ) {
        if (ResponseHeadersAlreadySent) {
            _connection.networkStream.Write ( body );
            return;
        }

        ResponseHeadersAlreadySent = true;
        PendingResponseStream = null;
        int headerSize = HttpResponseSerializer.GetResponseHeadersBytes ( _connection.responsePool.Memory.Span, Response );
        Memory<byte> responseBuffer = _connection.responsePool.Memory;

        if (headerSize + body.Length <= responseBuffer.Length) {
            body.CopyTo ( responseBuffer.Span [ headerSize.. ] );
            _connection.networkStream.Write ( responseBuffer.Span [ ..(headerSize + body.Length) ] );
        }
        else {
            _connection.networkStream.Write ( responseBuffer.Span [ ..headerSize ] );
            _connection.networkStream.Write ( body );
        }
    }

    internal ValueTask WritePendingResponseHeadersAsync ( CancellationToken cancellationToken ) {
        return PendingResponseStream is { HasPendingHeaders: true } pending
            ? pending.WritePendingHeadersAsync ( cancellationToken )
            : ValueTask.CompletedTask;
    }

    internal void PublishResponse () {
        if (!ResponseHeadersAlreadySent) {
            if (ShouldSkipRequestBodyDrain) {
                KeepAlive = false;
            }

            PrepareResponseConnectionHeader ();
            Response.PrepareEmptyResponse ();
            WriteHttpResponseHeaders ();
        }

        Stream outputStream = PendingResponseStream ?? _connection.networkStream;
        outputStream.Flush ();
        Request.FinalResponsePublished = true;
    }

    internal void PrepareResponseConnectionHeader () {
        if (ShouldCloseConnection) {
            Response.Headers.Set ( HttpConnection.ConnectionCloseHeader );
        }
    }

    // 2026-12-31: a final response that skips draining an expected body closes the
    // connection (RFC 9110 §10.1.1), so the response must advertise Connection: close.
    internal bool ShouldCloseConnection => !KeepAlive || !Request.CanKeepAlive || ShouldSkipRequestBodyDrain;

    internal bool ShouldSkipRequestBodyDrain => Request.IsExpectingContinue
        && Request._readingStream is null
        && Request.HasBody;

    internal bool IsAborted { get; private set; }

    /// <summary>
    /// Gets the HTTP request associated with this session.
    /// </summary>
    public HttpRequest Request { get; }

    /// <summary>
    /// Gets the HTTP response associated with this session.
    /// </summary>
    public HttpResponse Response { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the connection should be kept alive.
    /// </summary>
    public bool KeepAlive { get; set; } = true;

    /// <summary>
    /// Gets the associated <see cref="HttpHostClient"/> with this HTTP context.
    /// </summary>
    public HttpHostClient Client { get; }

    /// <summary>
    /// Gets the associated <see cref="HttpHost"/> which created this HTTP context.
    /// </summary>
    public HttpHost Host => _host;

    /// <summary>
    /// Aborts the underlying network stream, forcibly closing the connection.
    /// </summary>
    public void Abort () {
        IsAborted = true;
        _connection.networkStream.Close ();
    }

    internal HttpHostContext ( HttpHost host, HttpConnection connection, HttpRequestBase baseRequest, HttpHostClient client ) {
        Client = client;
        _connection = connection;
        _host = host;

        Request = new HttpRequest ( baseRequest, _connection.networkStream, client );
        Response = new HttpResponse ( this, _connection.networkStream );
    }

    /// <summary>
    /// Represents an HTTP request.
    /// </summary>
    public sealed class HttpRequest {

        bool wasExpectationSent = false;
        private readonly Stream _networkStream;
        private readonly HttpHostClient _client;
        internal HttpRequestStream? _requestStream;
        private HttpRequestBase _baseRequest;
        internal EndableStream? _readingStream;
        private HttpHeaderList? _headers;

        internal bool CanKeepAlive => _baseRequest.CanKeepAlive;
        internal bool IsExpectingContinue => _baseRequest.IsExpecting100;
        internal bool FinalResponsePublished { get; set; }

        /// <summary>
        /// Gets the HTTP method (e.g., GET, POST) of the request.
        /// </summary>
        public string Method { get => _baseRequest.Method; }

        /// <summary>
        /// Gets the path of the requested resource.
        /// </summary>
        public string Path { get => _baseRequest.Path; }

        /// <summary>
        /// Gets the content length of the request.
        /// </summary>
        public long ContentLength { get => _baseRequest.ContentLength; }

        /// <summary>
        /// Gets a value indicating whether the request <b>may</b> have a message body.
        /// </summary>
        /// <remarks>
        /// This property returns <c>true</c> if the content length is greater than zero or if the request uses chunked transfer encoding,
        /// indicating that a body <b>may</b> be present. However, for chunked encoding, the actual content could still be empty even when this property returns true.
        /// Use this property to determine whether it is necessary to attempt reading or processing the request body, but do not assume that a body is always present.
        /// </remarks>
        public bool HasBody { get => ContentLength > 0 || _baseRequest.IsChunked; }

        /// <summary>
        /// Gets the headers associated with the request.
        /// </summary>
        public HttpHeaderList Headers => _headers ??= new HttpHeaderList ( _baseRequest.Headers.ToArray (), readOnly: true );

        /// <summary>
        /// Gets the stream containing the content of the request.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The request still requires a 100 Continue reply, but the final response has already been sent.
        /// </exception>
        public Stream GetRequestStream () {
            return GetRequestStreamCore ( true );
        }

        internal Stream GetRequestStreamCore ( bool sendExpectation ) {
            if (ContentLength == 0) {
                return Stream.Null;
            }

            if (_readingStream is { }) {

                if (_readingStream.IsEnded) {
                    return Stream.Null;
                }
                else {
                    return _readingStream;
                }
            }

            if (IsExpectingContinue && !wasExpectationSent && sendExpectation) {
                if (FinalResponsePublished) {
                    throw new InvalidOperationException ( SR.HttpHostContext_InputStreamUnavailable );
                }

                _requestStream ??= new HttpRequestStream ( _networkStream, _baseRequest );
                wasExpectationSent = HttpResponseSerializer.WriteExpectationContinue ( _requestStream );

                if (!wasExpectationSent)
                    throw new InvalidOperationException ( SR.HttpHostContext_InputStreamUnavailable );
            }

            _requestStream ??= new HttpRequestStream ( _networkStream, _baseRequest );

            _readingStream = _baseRequest.IsChunked switch {
                true => new HttpChunkedReadStream2 ( _requestStream ),
                false => _requestStream
            };

            _readingStream.Client = _client;
            return _readingStream;
        }

        internal HttpRequest ( HttpRequestBase request, Stream networkStream, HttpHostClient client ) {
            _client = client;
            _baseRequest = request;
            _networkStream = networkStream;
        }
    }

    /// <summary>
    /// Represents an HTTP response.
    /// </summary>
    public sealed class HttpResponse {
        private static readonly ReadOnlyMemory<byte> DateHeaderName = "Date"u8.ToArray ();
        private static readonly ReadOnlyMemory<byte> ServerHeaderName = "Server"u8.ToArray ();
        private static long _cachedDateSecond = -1;
        private static byte [] _cachedDateValue = Array.Empty<byte> ();
        private static string? _cachedServerName;
        private static byte [] _cachedServerValue = Array.Empty<byte> ();

        private Stream _baseOutputStream;
        private HttpHostContext _session;
        internal bool headersSent = false;

        /// <summary>
        /// Gets or sets the HTTP status code of the response.
        /// </summary>
        public int StatusCode { get; set; }

        /// <summary>
        /// Gets or sets the status description of the response.
        /// </summary>
        public string StatusDescription { get; set; }

        /// <summary>
        /// Gets or sets the list of headers associated with the response.
        /// </summary>
        public HttpHeaderList Headers { get; set; }

        /// <summary>
        /// Asynchronously gets the content stream for the response.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation, with the response content stream as the result.</returns>
        /// <exception cref="InvalidOperationException">Thrown when unable to obtain an output stream for the response.</exception>
        public Task<Stream> GetResponseStreamAsync ( bool chunked = false ) {
            try {
                PrepareResponseStream ( chunked );

                if (StatusForbidsResponseBody ( StatusCode )) {
                    return GetNoBodyResponseStreamAsync ();
                }

                if (chunked)
                    return GetResponseStreamAsyncCore ( chunked: true );

                if (StatusCode == 101 && IsUpgradeResponse ()) {
                    return GetResponseStreamAsyncCore ( chunked: false );
                }

                _session.ResponseHeadersAlreadySent = true;
                int headerSize = HttpResponseSerializer.GetResponseHeadersBytes ( _session._connection.responsePool.Memory.Span, this );
                var outputStream = new UndisposableNetworkStream (
                    _baseOutputStream,
                    _session._connection.responsePool.Memory,
                    headerSize,
                    () => _session.PendingResponseStream = null,
                    GetDeclaredContentLength (),
                    _session.Abort,
                    _session.Abort );
                _session.PendingResponseStream = outputStream;
                headersSent = true;
                return Task.FromResult<Stream> ( outputStream );
            }
            catch (Exception ex) {
                return Task.FromException<Stream> ( ex );
            }
        }

        private async Task<Stream> GetNoBodyResponseStreamAsync () {
            await _session.WriteHttpResponseHeadersAsync ().ConfigureAwait ( false );
            headersSent = true;
            return Stream.Null;
        }

        private async Task<Stream> GetResponseStreamAsyncCore ( bool chunked ) {
            await _session.WriteHttpResponseHeadersAsync ().ConfigureAwait ( false );
            headersSent = true;
            return CreateOutputStream ( chunked );
        }

        private bool IsUpgradeResponse () {
            return Headers.Contains ( HttpHeaderName.Upgrade );
        }

        internal Stream GetResponseStream ( bool chunked = false ) {
            PrepareResponseStream ( chunked );

            if (StatusForbidsResponseBody ( StatusCode )) {
                _session.WriteHttpResponseHeaders ();
                headersSent = true;
                return Stream.Null;
            }

            if (chunked || StatusCode == 101 && IsUpgradeResponse ()) {
                _session.WriteHttpResponseHeaders ();
                headersSent = true;
                return CreateOutputStream ( chunked );
            }

            headersSent = true;
            _session.ResponseHeadersAlreadySent = true;
            int headerSize = HttpResponseSerializer.GetResponseHeadersBytes ( _session._connection.responsePool.Memory.Span, this );
            var outputStream = new UndisposableNetworkStream (
                _baseOutputStream,
                _session._connection.responsePool.Memory,
                headerSize,
                () => _session.PendingResponseStream = null,
                GetDeclaredContentLength (),
                _session.Abort,
                _session.Abort );
            _session.PendingResponseStream = outputStream;
            return outputStream;
        }

        /// <summary>
        /// Writes response headers and a known fixed-size body in a single operation.
        /// </summary>
        /// <param name="content">The response body bytes to write.</param>
        public void WriteInlineContent ( ReadOnlySpan<byte> content ) {
            // 2026-12-31: inline responses serialize headers immediately, so the
            // Connection: close decision must be applied before PrepareResponseStream.
            _session.PrepareResponseConnectionHeader ();
            PrepareResponseStream ( chunked: false );
            if (StatusForbidsResponseBody ( StatusCode )) {
                content = ReadOnlySpan<byte>.Empty;
            }

            ThrowIfExceedsDeclaredContentLength ( content.Length );
            ThrowIfBelowDeclaredContentLength ( content.Length );
            _session.WriteHttpResponse ( content );
            headersSent = true;
        }

        /// <summary>
        /// Asynchronously writes response headers and a known fixed-size body in a single operation.
        /// </summary>
        /// <param name="content">The response body bytes to write.</param>
        /// <param name="cancellationToken">A token used to cancel the write operation.</param>
        public ValueTask WriteInlineContentAsync ( ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default ) {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled ( cancellationToken );

            // 2026-12-31: inline responses serialize headers immediately, so the
            // Connection: close decision must be applied before PrepareResponseStream.
            _session.PrepareResponseConnectionHeader ();
            PrepareResponseStream ( chunked: false );
            if (StatusForbidsResponseBody ( StatusCode )) {
                content = ReadOnlyMemory<byte>.Empty;
            }

            ThrowIfExceedsDeclaredContentLength ( content.Length );
            ThrowIfBelowDeclaredContentLength ( content.Length );
            _session.ResponseHeadersAlreadySent = true;
            _session.PendingResponseStream = null;
            headersSent = true;

            int headerSize = HttpResponseSerializer.GetResponseHeadersBytes ( _session._connection.responsePool.Memory.Span, this );
            Memory<byte> responseBuffer = _session._connection.responsePool.Memory;

            if (headerSize + content.Length <= responseBuffer.Length) {
                content.CopyTo ( responseBuffer [ headerSize.. ] );
                return _baseOutputStream.WriteAsync ( responseBuffer [ ..(headerSize + content.Length) ], cancellationToken );
            }

            return WriteInlineContentLargeAsync ( content, headerSize, cancellationToken );
        }

        private async ValueTask WriteInlineContentLargeAsync ( ReadOnlyMemory<byte> content, int headerSize, CancellationToken cancellationToken ) {
            await _baseOutputStream.WriteAsync ( _session._connection.responsePool.Memory [ ..headerSize ], cancellationToken ).ConfigureAwait ( false );
            await _baseOutputStream.WriteAsync ( content, cancellationToken ).ConfigureAwait ( false );
        }

        internal void PrepareEmptyResponse () {
            if (StatusForbidsResponseBody ( StatusCode )) {
                Headers.Remove ( HttpHeaderName.ContentLength );
                Headers.Remove ( HttpHeaderName.TransferEncoding );
            }
            else {
                Headers.Set ( HttpConnection.EmptyContentLengthHeader );
            }
        }

        private void PrepareResponseStream ( bool chunked ) {
            if (headersSent) {
                throw new InvalidOperationException ( SR.HttpHostContext_HeadersAlreadySent );
            }

            if (StatusForbidsResponseBody ( StatusCode )) {
                // 2026-12-28: even a chunk terminator would corrupt the next keep-alive response.
                PrepareEmptyResponse ();
            }
            else if (chunked) {
                Headers.Set ( new HttpHeader ( HttpHeaderName.TransferEncoding, "chunked" ) );
                Headers.Remove ( HttpHeaderName.ContentLength );
            }
            else {
                if (!Headers.Contains ( HttpHeaderName.ContentLength ) &&
                    !Headers.Get ( HttpHeaderName.Upgrade ).Contains ( "websocket" )) {

                    throw new InvalidOperationException ( SR.HttpHostContext_ContentLengthRequired );
                }
            }

            // 2026-12-31: stream responses serialize headers inside GetResponseStream/
            // GetResponseStreamAsync, before HttpConnection can prepare the connection
            // header after the handler returns. Announce Connection: close here (RFC 9110
            // section 7.6.1) so the header is on the wire before the connection closes.
            _session.PrepareResponseConnectionHeader ();
        }

        [MethodImpl ( MethodImplOptions.AggressiveInlining )]
        private static bool StatusForbidsResponseBody ( int statusCode ) {
            return statusCode is 204 or 304;
        }

        // 2026-12-30: parse the declared Content-Length so response writes past it can be
        // rejected; absent or invalid values disable the check instead of breaking the response.
        private long GetDeclaredContentLength () {
            string [] values = Headers.Get ( HttpHeaderName.ContentLength );

            if (values.Length == 0)
                return -1;

            return long.TryParse ( values [ 0 ], NumberStyles.None, CultureInfo.InvariantCulture, out long contentLength ) && contentLength >= 0
                ? contentLength
                : -1;
        }

        private void ThrowIfExceedsDeclaredContentLength ( long length ) {
            long declaredContentLength = GetDeclaredContentLength ();

            if (declaredContentLength >= 0 && length > declaredContentLength) {
                _session.Abort ();
                throw new ProtocolViolationException ( SR.HttpHostContext_ContentLengthExceeded );
            }
        }

        // 2026-12-31: an inline body shorter than the declared Content-Length would
        // desync keep-alive framing; reject it before any header reaches the wire.
        private void ThrowIfBelowDeclaredContentLength ( long length ) {
            long declaredContentLength = GetDeclaredContentLength ();

            if (declaredContentLength >= 0 && length < declaredContentLength) {
                _session.Abort ();
                throw new InvalidOperationException ( SR.HttpHostContext_ContentLengthUnderflow );
            }
        }

        private Stream CreateOutputStream ( bool chunked ) {
            return chunked switch {
                true => new HttpChunkedWriteStream ( _baseOutputStream ),
                false => new UndisposableNetworkStream ( _baseOutputStream )
            };
        }

        private static HttpHeader CreateDateHeader () {
            long currentSecond = DateTimeOffset.UtcNow.ToUnixTimeSeconds ();
            byte [] dateValue = Volatile.Read ( ref _cachedDateValue );

            if (Volatile.Read ( ref _cachedDateSecond ) != currentSecond || dateValue.Length == 0) {
                dateValue = Encoding.ASCII.GetBytes ( DateTime.UtcNow.ToString ( "R", CultureInfo.InvariantCulture ) );
                Volatile.Write ( ref _cachedDateValue, dateValue );
                Volatile.Write ( ref _cachedDateSecond, currentSecond );
            }

            return HttpHeader.CreateUnchecked ( DateHeaderName, dateValue );
        }

        private static HttpHeader CreateServerHeader () {
            string serverName = HttpHost.ServerNameHeader;
            string? cachedName = Volatile.Read ( ref _cachedServerName );
            byte [] serverValue = Volatile.Read ( ref _cachedServerValue );

            if (!string.Equals ( cachedName, serverName, StringComparison.Ordinal ) || serverValue.Length == 0) {
                serverValue = Encoding.UTF8.GetBytes ( serverName );
                Volatile.Write ( ref _cachedServerValue, serverValue );
                Volatile.Write ( ref _cachedServerName, serverName );
            }

            return HttpHeader.CreateUnchecked ( ServerHeaderName, serverValue );
        }

        internal HttpResponse ( HttpHostContext session, Stream httpSessionStream ) {
            _session = session;
            _baseOutputStream = httpSessionStream;

            StatusCode = 200;
            StatusDescription = "Ok";

            Headers = new HttpHeaderList ( 4 )
            {
                CreateDateHeader (),
                CreateServerHeader ()
            };
        }
    }
}
