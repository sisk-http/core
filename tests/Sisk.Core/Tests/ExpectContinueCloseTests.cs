// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   ExpectContinueCloseTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

// 2026-12-31: Regression tests for SISK-EXPECT-DEFAULT-CLOSE-001. On the Default
// (HttpListener/HTTP.sys) engine, a final response sent before an Expect: 100-continue
// body was read kept the connection alive without Connection: close, so the next
// request on a reused connection was consumed as the unread body and the client hung
// until the idle timeout. RFC 9110 §10.1.1: such a server SHOULD send Connection: close.
// These tests run on both engines (SISK_TEST_ENGINE=Default|Cadente) over raw loopback
// sockets with short timeouts.
[TestClass]
public sealed class ExpectContinueCloseTests {
    private const int MaxContentLength = 1024;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [TestMethod]
    public async Task Expect413WithoutBody_ClosesConnectionAndDoesNotServeNextRequest () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /echo HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 4096\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 413" );
        StringAssert.Contains ( response, "Connection: close" );
        // 2026-12-31: Do not assert on the presence of 100 Continue here: the non-Windows
        // HttpListener emits it before the final response, unlike HTTP.sys. The contract
        // under test is the close + EOF below.
        Assert.IsTrue ( eof, $"Connection must be closed after the 413. Raw: {response}" );

        // The connection is gone: a follow-up GET must not be served with a 200.
        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task NoExpect413WithBody_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        string body = new string ( 'b', 4096 );
        await WriteAsciiAsync ( stream,
            $"POST /echo HTTP/1.1\r\nHost: localhost\r\nContent-Length: 4096\r\n\r\n{body}" );

        string response = await ReadResponseAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 413" );
        // 2026-12-31: On Windows both engines drain the sent body and keep the connection
        // alive here. The non-Windows HttpListener closes instead; accept either, but when
        // it stays open the next request must be served (checked below).
        bool closed = HasConnectionClose ( response );

        await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
        string okResponse = await ReadUntilClosedAsync ( stream );
        if (!closed) {
            StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
            StringAssert.EndsWith ( okResponse, "ok" );
        }
        else {
            Assert.IsFalse ( okResponse.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
                $"Closed connection must not serve the next request. Raw: {okResponse}" );
        }
    }

    [TestMethod]
    public async Task ExpectHandlerThatIgnoresBody_ClosesConnectionWithout100 () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /drop HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "drop" );
        StringAssert.Contains ( response, "Connection: close" );
        // See Expect413WithoutBody_ClosesConnectionAndDoesNotServeNextRequest: the
        // non-Windows HttpListener may emit 100 Continue before the final response.
        Assert.IsTrue ( eof, $"Connection must be closed after the unread Expect body. Raw: {response}" );

        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task ExpectHandlerThatReadsBody_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /echo HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        string interim = await ReadResponseAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, new string ( 'b', 512 ) );
        string response = await ReadResponseAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "echo=512" );
        Assert.IsFalse ( HasConnectionClose ( response ),
            $"A read Expect body must keep the connection alive. Raw: {response}" );

        await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
        string okResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    [TestMethod]
    public async Task ExpectHandlerThatReadsPartially_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /readpart HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        string interim = await ReadResponseAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, new string ( 'b', 512 ) );
        string response = await ReadResponseAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "read=100" );
        Assert.IsFalse ( HasConnectionClose ( response ),
            $"A partially read Expect body is drained and must keep the connection alive. Raw: {response}" );

        await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
        string okResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    [TestMethod]
    public async Task HttpClientExpectOverLimit_Gets413AndNextGetSucceeds () {
        using var host = StartServer ();
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

        using var handler = new SocketsHttpHandler ();
        using var client = new HttpClient ( handler ) { Timeout = IoTimeout };
        client.DefaultRequestHeaders.ExpectContinue = true;

        using var content = new StringContent ( new string ( 'b', 4096 ) );
        using HttpResponseMessage post = await client.PostAsync ( new Uri ( prefix, "/echo" ), content );
        Assert.AreEqual ( 413, (int) post.StatusCode );

        using HttpResponseMessage get = await client.GetAsync ( new Uri ( prefix, "/ok" ) );
        Assert.AreEqual ( 200, (int) get.StatusCode );
        Assert.AreEqual ( "ok", await get.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    public async Task ExpectHandlerThatThrows_ClosesConnectionWithout100 () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /throw HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 500" );
        StringAssert.Contains ( response, "Connection: close" );
        // 2026-12-31: Do not assert on the absence of 100 Continue here: the non-Windows
        // HttpListener may emit it before the final response. The contract under test
        // is 500 + Connection: close + EOF.
        Assert.IsTrue ( eof, $"Connection must be closed after the unread Expect body on the exception path. Raw: {response}" );

        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task ExpectHandlerThatThrowsAfterReadingBody_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /throw-read HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        string interim = await ReadResponseAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, new string ( 'b', 512 ) );
        string response = await ReadResponseAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 500" );
        // 2026-12-31: On Windows both engines keep the connection alive here. The
        // non-Windows HttpListener closes instead; accept either, but when it stays
        // open the next request must be served (checked below).
        bool closed = HasConnectionClose ( response );
        if (!closed) {
            await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
            string okResponse = await ReadUntilClosedAsync ( stream );
            StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
            StringAssert.EndsWith ( okResponse, "ok" );
        }
    }

    [TestMethod]
    public async Task ExpectHandlerThatThrowsWithZeroLengthBody_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /throw HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 0\r\n\r\n" );

        string response = await ReadResponseAsync ( stream );
        // 2026-12-31: The non-Windows HttpListener may emit 100 Continue before the
        // final response even for a zero-length body; read past the interim.
        if (response.StartsWith ( "HTTP/1.1 100", StringComparison.Ordinal )) {
            response = await ReadResponseAsync ( stream );
        }

        StringAssert.Contains ( response, "HTTP/1.1 500" );
        // 2026-12-31: On Windows both engines keep the connection alive here. The
        // non-Windows HttpListener closes instead; accept either, but when it stays
        // open the next request must be served (checked below).
        bool closed = HasConnectionClose ( response );
        if (!closed) {
            await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
            string okResponse = await ReadUntilClosedAsync ( stream );
            StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
            StringAssert.EndsWith ( okResponse, "ok" );
        }
    }

    // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001 follow-up): streaming responses flush
    // their headers during the handler, before HttpServer Step 4, so the unread Expect
    // close decision must be applied before the first response write. These tests pin
    // Connection: close + EOF for a streaming/SSE response that never reads the body.
    [TestMethod]
    public async Task ExpectStreamingResponseWithoutReadingBody_ClosesConnection () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /streamresp HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "hello" );
        StringAssert.Contains ( response, "Connection: close" );
        // 2026-12-31: Do not assert EOF here: on Windows HTTP.sys the socket may stay
        // half-open until the idle timeout even with Connection: close and KeepAlive=false
        // set before the first write (the header above is the contract). The follow-up
        // GET below proves the connection is not reused for another request. Also do not
        // assert on 100 Continue: the non-Windows HttpListener may emit it first.
        _ = eof;

        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task ExpectChunkedStreamingResponseWithoutReadingBody_ClosesConnection () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /streamresp HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nTransfer-Encoding: chunked\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "hello" );
        StringAssert.Contains ( response, "Connection: close" );
        // 2026-12-31: See ExpectStreamingResponseWithoutReadingBody_ClosesConnection:
        // assert Connection: close + follow-up not served, not EOF (HTTP.sys may keep
        // the socket half-open until the idle timeout).
        _ = eof;

        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task ExpectSseResponseWithoutReadingBody_ClosesConnection () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /sse HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nTransfer-Encoding: chunked\r\n\r\n" );

        (string response, bool eof) = await ReadUntilEofOrIdleAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "hello" );
        StringAssert.Contains ( response, "Connection: close" );
        // 2026-12-31: See ExpectStreamingResponseWithoutReadingBody_ClosesConnection:
        // assert Connection: close + follow-up not served, not EOF (HTTP.sys may keep
        // the socket half-open until the idle timeout).
        _ = eof;

        string? followUp = await TrySendAndReadAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\n\r\n" );
        Assert.IsTrue ( followUp is null || !followUp.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ),
            $"Closed connection must not serve the next request. Raw: {followUp}" );
    }

    [TestMethod]
    public async Task ExpectStreamingResponseAfterReadingBody_KeepsConnectionAlive () {
        using var host = StartServer ();

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        await using var stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            $"POST /streamresp-read HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 512\r\n\r\n" );

        string interim = await ReadResponseAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, new string ( 'b', 512 ) );
        string response = await ReadResponseAsync ( stream );
        StringAssert.Contains ( response, "HTTP/1.1 200" );
        StringAssert.Contains ( response, "hello" );
        // 2026-12-31: On Windows both engines keep the connection alive here. The
        // non-Windows HttpListener closes instead; accept either, but when it stays
        // open the next request must be served (checked below).
        bool closed = HasConnectionClose ( response );
        if (!closed) {
            await WriteAsciiAsync ( stream, "GET /ok HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" );
            string okResponse = await ReadUntilClosedAsync ( stream );
            StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
            StringAssert.EndsWith ( okResponse, "ok" );
        }
    }

    private static bool HasConnectionClose ( string response ) =>
        response.Contains ( "Connection: close", StringComparison.OrdinalIgnoreCase );

    private static HttpServerHostContext StartServer () {
        bool useCadente = string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase );
        return TestHost.Start ( router => {
            router.MapPost ( "/echo", ( HttpRequest request ) => new HttpResponse ( $"echo={request.RawBody.Length}" ) );
            router.MapPost ( "/drop", ( HttpRequest request ) => new HttpResponse ( "drop" ) );
            router.MapPost ( "/readpart", ( HttpRequest request ) => {
                using Stream stream = request.GetRequestStream ();
                byte [] buffer = new byte [ 100 ];
                int read = stream.Read ( buffer, 0, buffer.Length );
                return new HttpResponse ( $"read={read}" );
            } );
            router.MapPost ( "/throw", ( HttpRequest request ) => throw new InvalidOperationException ( "boom" ) );
            router.MapPost ( "/throw-read", ( HttpRequest request ) => {
                _ = request.RawBody.Length;
                throw new InvalidOperationException ( "boom-read" );
            } );
            // 2026-12-31 (SISK-EXPECT-DEFAULT-CLOSE-001, streaming follow-up): streaming
            // response and SSE routes that never read the request body, plus a control
            // that reads the body before streaming.
            router.MapPost ( "/streamresp", ( HttpRequest request ) => {
                var stream = request.GetResponseStream ();
                stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
                return stream.Close ();
            } );
            router.MapPost ( "/streamresp-read", ( HttpRequest request ) => {
                _ = request.RawBody.Length;
                var stream = request.GetResponseStream ();
                stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
                return stream.Close ();
            } );
            router.MapPost ( "/sse", ( HttpRequest request ) => {
                var eventSource = request.GetEventSource ();
                eventSource.Send ( "hello" );
                return eventSource.Close ();
            } );
            router.MapGet ( "/ok", ( HttpRequest request ) => new HttpResponse ( "ok" ) );
        }, config => {
            config.MaximumContentLength = MaxContentLength;
            if (useCadente)
                config.Engine = new CadenteHttpServerEngine ();
        } );
    }

    private static async Task ConnectAsync ( TcpClient client, HttpServerHostContext host ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var timeout = new CancellationTokenSource ( IoTimeout );
        SocketException? lastError = null;

        foreach (IPAddress address in await Dns.GetHostAddressesAsync ( prefix.Host, timeout.Token )) {
            try {
                await client.ConnectAsync ( address, prefix.Port, timeout.Token );
                return;
            }
            catch (SocketException ex) {
                lastError = ex;
            }
        }

        throw lastError ?? new SocketException ( (int) SocketError.HostNotFound );
    }

    private static async Task WriteAsciiAsync ( NetworkStream stream, string text ) =>
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( text ) );

    // Reads until the end of one response (headers + Content-Length/chunked body), bounded by IoTimeout.
    private static async Task<string> ReadResponseAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var sink = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        while (true) {
            int read = await stream.ReadAsync ( buffer, timeout.Token );
            if (read == 0)
                break;

            sink.Write ( buffer, 0, read );
            string text = Encoding.ASCII.GetString ( sink.ToArray () );
            if (IsResponseComplete ( text ))
                break;
        }

        return Encoding.ASCII.GetString ( sink.ToArray () );
    }

    // Reads until EOF (connection closed) or the idle timeout; reports whether EOF was reached.
    private static async Task<(string Text, bool Eof)> ReadUntilEofOrIdleAsync ( NetworkStream stream ) {
        using var idle = new CancellationTokenSource ( IoTimeout );
        using var sink = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];
        bool eof = false;

        try {
            while (true) {
                int read = await stream.ReadAsync ( buffer, idle.Token );
                if (read == 0) {
                    eof = true;
                    break;
                }

                sink.Write ( buffer, 0, read );
            }
        }
        catch (OperationCanceledException) {
            // idle timeout: connection still open
        }
        catch (IOException) {
            eof = true;
        }

        return (Encoding.ASCII.GetString ( sink.ToArray () ), eof);
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var sink = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        try {
            while (true) {
                int read = await stream.ReadAsync ( buffer, timeout.Token );
                if (read == 0)
                    break;

                sink.Write ( buffer, 0, read );
            }
        }
        catch (IOException) {
            // RST after Connection: close is treated as closed.
        }

        return Encoding.ASCII.GetString ( sink.ToArray () );
    }

    private static async Task<string?> TrySendAndReadAsync ( NetworkStream stream, string request ) {
        try {
            await WriteAsciiAsync ( stream, request );
            return await ReadUntilEofOrIdleAsync ( stream ).ContinueWith ( t => t.Result.Text );
        }
        catch (Exception) {
            return null;
        }
    }

    private static bool IsResponseComplete ( string text ) {
        int headerEnd = text.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        if (headerEnd < 0)
            return false;

        string headers = text [ ..headerEnd ];
        string rest = text [ (headerEnd + 4) .. ];

        // 100 Continue is a header-only interim response with no body.
        if (headers.StartsWith ( "HTTP/1.1 100", StringComparison.Ordinal ))
            return true;

        if (headers.Contains ( "Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase )) {
            return rest.EndsWith ( "0\r\n\r\n", StringComparison.Ordinal );
        }

        foreach (string line in headers.Split ( "\r\n" )) {
            if (line.StartsWith ( "Content-Length:", StringComparison.OrdinalIgnoreCase )
                && int.TryParse ( line [ "Content-Length:".Length .. ].Trim (), out int length)) {
                return rest.Length >= length;
            }
        }

        return false;
    }
}
