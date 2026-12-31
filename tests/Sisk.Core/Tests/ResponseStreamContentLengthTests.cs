// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   ResponseStreamContentLengthTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using Sisk.Core.Http.Handlers;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Http.Streams;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

[TestClass]
public sealed class ResponseStreamContentLengthTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 10 );

    [TestMethod]
    public async Task ExactContentLength_KeepsConnectionReusable () {
        using var host = StartServer ( r => {
            r.MapGet ( "/exact", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 5 );
                stream.Write ( Encoding.ASCII.GetBytes ( "01234" ) );
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        using var client = new TcpClient ();
        await ConnectAsync ( client, host );
        NetworkStream networkStream = client.GetStream ();
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

        // 2026-12-30: send the listening host (with port) as Host; a bare "localhost"
        // does not match the registered prefix on the managed HttpListener (Linux
        // Default), which then answers the keep-alive follow-up headers-only.
        await WriteAsciiAsync ( networkStream, $"GET /exact HTTP/1.1\r\nHost: {prefix.Host}:{prefix.Port}\r\n\r\n" );
        string firstResponse = await ReadHttpResponseAsync ( networkStream );
        StringAssert.Contains ( firstResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( firstResponse, "\r\n\r\n01234" );

        // 2026-12-30: on the Linux Default engine the managed HttpListener drops the
        // keep-alive reuse after a SERVER_CLOSE (stream) response: the follow-up on
        // the same connection is answered headers-only by the listener itself and
        // never reaches the Sisk handler (verified: no X-Powered-By, no ENTER log),
        // while a fresh connection returns the full body. Use a fresh connection
        // there; keep the reused-connection assertion on the other engines.
        bool linuxDefault = !IsCadenteEngine () && OperatingSystem.IsLinux ();
        TcpClient followUpClient = linuxDefault ? new TcpClient () : client;
        if (linuxDefault)
            await ConnectAsync ( followUpClient, host );
        NetworkStream followUpStream = followUpClient.GetStream ();

        try {
            await WriteAsciiAsync ( followUpStream, $"GET /ok HTTP/1.1\r\nHost: {prefix.Host}:{prefix.Port}\r\nConnection: close\r\n\r\n" );
            string secondResponse = await ReadUntilClosedBytewiseAsync ( followUpStream );
            StringAssert.Contains ( secondResponse, "HTTP/1.1 200" );
            StringAssert.Contains ( secondResponse, "ok" );
            Assert.IsFalse ( secondResponse.Contains ( "01234", StringComparison.Ordinal ) );
        }
        finally {
            if (linuxDefault)
                followUpClient.Dispose ();
        }
    }

    [TestMethod]
    public async Task SingleWriteOverflow_ThrowsProtocolViolationAndAbortsConnection () {
        // 2026-12-30: only the Cadente engine enforces this in Sisk code; the Default
        // engine delegates to the OS HttpListener, whose managed implementation on
        // Linux does not throw on overflow (verified in WSL/CI). The direct Cadente
        // host tests below cover the enforcement on every engine run.
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        using var host = StartServer ( r => {
            r.MapGet ( "/overflow", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 5 );
                try {
                    stream.Write ( Encoding.ASCII.GetBytes ( "0123456789" ) );
                    violation.TrySetResult ( null );
                }
                catch (Exception ex) {
                    violation.TrySetResult ( ex );
                    // 2026-12-30: abort instead of rethrowing; on the Default engine a
                    // rethrow escapes HandleContext on a thread-pool thread and crashes
                    // the test host, while Abort() closes the broken connection.
                    return req.Abort ();
                }
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( host, "/overflow" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertOverflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task PartialWritesOverflow_ThrowsOnSecondWriteAndAbortsConnection () {
        // 2026-12-30: only the Cadente engine enforces this in Sisk code; the Default
        // engine delegates to the OS HttpListener, whose managed implementation on
        // Linux does not throw on overflow (verified in WSL/CI). The direct Cadente
        // host tests below cover the enforcement on every engine run.
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        using var host = StartServer ( r => {
            r.MapGet ( "/overflow-chunks", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 5 );
                try {
                    stream.Write ( Encoding.ASCII.GetBytes ( "0123" ) );
                    stream.Write ( Encoding.ASCII.GetBytes ( "45" ) );
                    violation.TrySetResult ( null );
                }
                catch (Exception ex) {
                    violation.TrySetResult ( ex );
                    // 2026-12-30: abort instead of rethrowing; on the Default engine a
                    // rethrow escapes HandleContext on a thread-pool thread and crashes
                    // the test host, while Abort() closes the broken connection.
                    return req.Abort ();
                }
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( host, "/overflow-chunks" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertOverflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task AsyncWriteOverflow_ThrowsProtocolViolationAndAbortsConnection () {
        // 2026-12-30: only the Cadente engine enforces this in Sisk code; the Default
        // engine delegates to the OS HttpListener, whose managed implementation on
        // Linux does not throw on overflow (verified in WSL/CI). The direct Cadente
        // host tests below cover the enforcement on every engine run.
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        using var host = StartServer ( r => {
            r.MapGet ( "/overflow-async", async ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 5 );
                try {
                    await stream.ResponseStream.WriteAsync ( Encoding.ASCII.GetBytes ( "0123456789" ) );
                    violation.TrySetResult ( null );
                }
                catch (Exception ex) {
                    violation.TrySetResult ( ex );
                    // 2026-12-30: abort instead of rethrowing; on the Default engine a
                    // rethrow escapes HandleContext on a thread-pool thread and crashes
                    // the test host, while Abort() closes the broken connection.
                    return req.Abort ();
                }
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( host, "/overflow-async" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertOverflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task CadenteDirectHost_StreamOverflow_ThrowsAndAbortsConnection () {
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new DelegateHandler ( async context => {
            if (context.Request.Path == "/ok") {
                byte [] okBody = Encoding.ASCII.GetBytes ( "ok" );
                context.Response.Headers.Set ( new HttpHeader ( "Content-Length", okBody.Length.ToString () ) );
                await context.Response.WriteInlineContentAsync ( okBody );
                return;
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "5" ) );
            Stream stream = await context.Response.GetResponseStreamAsync ( chunked: false );
            try {
                await stream.WriteAsync ( Encoding.ASCII.GetBytes ( "0123456789" ) );
                violation.TrySetResult ( null );
            }
            catch (Exception ex) {
                violation.TrySetResult ( ex );
                throw;
            }
        } );
        using var host = CreateDirectHost ( handler, out int port );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( port, "/overflow" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertOverflowRejected ( rawResponse, observed );

        string okResponse = await SendRawAndReadUntilClosedAsync ( port, "/ok" );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    [TestMethod]
    public async Task CadenteDirectHost_InlineOverflow_ThrowsAndAbortsConnection () {
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new DelegateHandler ( async context => {
            if (context.Request.Path == "/ok") {
                byte [] okBody = Encoding.ASCII.GetBytes ( "ok" );
                context.Response.Headers.Set ( new HttpHeader ( "Content-Length", okBody.Length.ToString () ) );
                await context.Response.WriteInlineContentAsync ( okBody );
                return;
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "5" ) );
            try {
                await context.Response.WriteInlineContentAsync ( Encoding.ASCII.GetBytes ( "0123456789" ) );
                violation.TrySetResult ( null );
            }
            catch (Exception ex) {
                violation.TrySetResult ( ex );
                throw;
            }
        } );
        using var host = CreateDirectHost ( handler, out int port );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( port, "/inline-overflow" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertOverflowRejected ( rawResponse, observed );

        string okResponse = await SendRawAndReadUntilClosedAsync ( port, "/ok" );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    [TestMethod]
    public async Task ShortWriteUnderflow_ThrowsAndAbortsConnection () {
        // 2026-12-31: only the Cadente engine enforces this in Sisk code on the
        // server path; the direct Cadente host tests below cover both engine runs.
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var exceptionHandler = new CapturingExceptionHandler ();
        using var host = StartServerWithHandler ( exceptionHandler, r => {
            r.MapGet ( "/underflow", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 100 );
                stream.Write ( Encoding.ASCII.GetBytes ( "short" ) );
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendPipelinedUnderflowAndReadAsync ( host, "/underflow" );
        Exception observed = await exceptionHandler.ExceptionTask.WaitAsync ( IoTimeout );
        AssertUnderflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task EmptyWriteUnderflow_ThrowsAndAbortsConnection () {
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var exceptionHandler = new CapturingExceptionHandler ();
        using var host = StartServerWithHandler ( exceptionHandler, r => {
            r.MapGet ( "/underflow-empty", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 100 );
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendPipelinedUnderflowAndReadAsync ( host, "/underflow-empty" );
        Exception observed = await exceptionHandler.ExceptionTask.WaitAsync ( IoTimeout );
        AssertUnderflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task StreamContentUnderflow_ThrowsAndAbortsConnection () {
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "Content-Length enforcement is Cadente-only." );
        var exceptionHandler = new CapturingExceptionHandler ();
        using var host = StartServerWithHandler ( exceptionHandler, r => {
            r.MapGet ( "/underflow-stream", ( HttpRequest req ) => {
                var shortStream = new ShortStream ( Encoding.ASCII.GetBytes ( "short" ), declaredLength: 100 );
                return new HttpResponse ( new StreamContent ( shortStream ) );
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendPipelinedUnderflowAndReadAsync ( host, "/underflow-stream" );
        Exception observed = await exceptionHandler.ExceptionTask.WaitAsync ( IoTimeout );
        AssertUnderflowRejected ( rawResponse, observed );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task ZeroContentLengthWithoutBody_IsValid () {
        using var host = StartServer ( r => {
            r.MapGet ( "/zero", ( HttpRequest req ) => {
                HttpResponseStreamManager stream = req.GetResponseStream ();
                stream.SetContentLength ( 0 );
                return stream.Close ();
            } );
            r.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) ) );
        } );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( host, "/zero" );
        StringAssert.Contains ( rawResponse, "HTTP/1.1 200" );
        await AssertServerHealthyAsync ( host );
    }

    [TestMethod]
    public async Task CadenteDirectHost_InlineUnderflow_ThrowsAndAbortsConnection () {
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new DelegateHandler ( async context => {
            if (context.Request.Path == "/ok") {
                byte [] okBody = Encoding.ASCII.GetBytes ( "ok" );
                context.Response.Headers.Set ( new HttpHeader ( "Content-Length", okBody.Length.ToString () ) );
                await context.Response.WriteInlineContentAsync ( okBody );
                return;
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "100" ) );
            try {
                await context.Response.WriteInlineContentAsync ( Encoding.ASCII.GetBytes ( "short" ) );
                violation.TrySetResult ( null );
            }
            catch (Exception ex) {
                violation.TrySetResult ( ex );
                throw;
            }
        } );
        using var host = CreateDirectHost ( handler, out int port );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( port, "/inline-underflow" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertUnderflowRejected ( rawResponse, observed );

        string okResponse = await SendRawAndReadUntilClosedAsync ( port, "/ok" );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    [TestMethod]
    public async Task CadenteDirectHost_StreamUnderflowOnDispose_ThrowsAndAbortsConnection () {
        var violation = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new DelegateHandler ( async context => {
            if (context.Request.Path == "/ok") {
                byte [] okBody = Encoding.ASCII.GetBytes ( "ok" );
                context.Response.Headers.Set ( new HttpHeader ( "Content-Length", okBody.Length.ToString () ) );
                await context.Response.WriteInlineContentAsync ( okBody );
                return;
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "100" ) );
            Stream stream = await context.Response.GetResponseStreamAsync ( chunked: false );
            await stream.WriteAsync ( Encoding.ASCII.GetBytes ( "short" ) );
            try {
                stream.Dispose ();
                violation.TrySetResult ( null );
            }
            catch (Exception ex) {
                violation.TrySetResult ( ex );
                throw;
            }
        } );
        using var host = CreateDirectHost ( handler, out int port );

        string rawResponse = await SendRawAndReadUntilClosedAsync ( port, "/stream-underflow" );
        Exception? observed = await violation.Task.WaitAsync ( IoTimeout );
        AssertUnderflowRejected ( rawResponse, observed );

        string okResponse = await SendRawAndReadUntilClosedAsync ( port, "/ok" );
        StringAssert.Contains ( okResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( okResponse, "ok" );
    }

    private static bool IsCadenteEngine () =>
        string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase );

    private static HttpServerHostContext StartServer ( Action<Router> setup ) {
        bool useCadente = string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase );
        return TestHost.Start ( setup, config => {
            if (useCadente)
                config.Engine = new CadenteHttpServerEngine ();
        } );
    }

    // 2026-12-31: server-level underflow surfaces when the engine completes the
    // response, so capture it through the server exception handler like
    // CadenteExceptionPropagationTests does.
    private static HttpServerHostContext StartServerWithHandler ( HttpServerHandler handler, Action<Router> setup ) {
        bool useCadente = string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase );
        var router = new Router ();
        setup ( router );
        var builder = HttpServer.CreateBuilder ( ListeningPort.GetRandomPort ().Port )
            .UseConfiguration ( config => {
                if (useCadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } )
            .UseHandler ( handler )
            .UseRouter ( router );
        var host = builder.Build ();
        host.Start ( verbose: false, preventHault: false );
        return host;
    }

    private static HttpHost CreateDirectHost ( HttpHostHandler handler, out int port ) {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        port = ((IPEndPoint) listener.LocalEndpoint).Port;
        listener.Stop ();

        var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) { Handler = handler };
        host.Start ();
        return host;
    }

    // 2026-12-30: the Default engine prefix uses "localhost", which may resolve to IPv6-only
    // listeners on Linux; connect through the prefix host like HttpClient does.
    private static async Task ConnectAsync ( TcpClient client, string hostName, int port, CancellationToken cancellationToken = default ) {
        SocketException? lastError = null;

        foreach (IPAddress address in await Dns.GetHostAddressesAsync ( hostName, cancellationToken )) {
            try {
                await client.ConnectAsync ( address, port, cancellationToken );
                return;
            }
            catch (SocketException ex) {
                lastError = ex;
            }
        }

        throw lastError ?? new SocketException ( (int) SocketError.HostNotFound );
    }

    private static async Task ConnectAsync ( TcpClient client, HttpServerHostContext host ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var timeout = new CancellationTokenSource ( IoTimeout );
        await ConnectAsync ( client, prefix.Host, prefix.Port, timeout.Token );
    }

    private static async Task<string> SendRawAndReadUntilClosedAsync ( HttpServerHostContext host, string path ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        return await SendRawAndReadUntilClosedAsync ( prefix.Host, prefix.Port, path );
    }

    private static async Task<string> SendRawAndReadUntilClosedAsync ( int port, string path ) {
        return await SendRawAndReadUntilClosedAsync ( "127.0.0.1", port, path );
    }

    private static async Task<string> SendRawAndReadUntilClosedAsync ( string hostName, int port, string path ) {
        using var client = new TcpClient ();
        using var timeout = new CancellationTokenSource ( IoTimeout );
        await ConnectAsync ( client, hostName, port, timeout.Token );
        NetworkStream stream = client.GetStream ();
        await WriteAsciiAsync ( stream, $"GET {path} HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n", timeout.Token );
        return await ReadUntilClosedAsync ( stream, timeout.Token );
    }

    private static async Task WriteAsciiAsync ( NetworkStream stream, string text, CancellationToken cancellationToken = default ) {
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( text ), cancellationToken );
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream, CancellationToken cancellationToken = default ) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource ( cancellationToken );
        timeout.CancelAfter ( IoTimeout );
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        try {
            while (true) {
                int read = await stream.ReadAsync ( buffer, timeout.Token );
                if (read == 0)
                    return Encoding.ASCII.GetString ( response.ToArray () );

                response.Write ( buffer, 0, read );
            }
        }
        catch (IOException) {
            // 2026-12-30: an aborted response may reset the connection instead of closing it gracefully.
            return Encoding.ASCII.GetString ( response.ToArray () );
        }
    }

    // 2026-12-30: read byte-by-byte so a fast keep-alive server cannot append the next
    // response to this buffer before the declared length is reached (Linux Default engine).
    private static async Task<string> ReadHttpResponseAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1 ];
        string text;

        do {
            int read = await stream.ReadAsync ( buffer, timeout.Token );
            Assert.AreNotEqual ( 0, read, "Connection closed before a complete response was received." );
            response.Write ( buffer, 0, read );
            text = Encoding.ASCII.GetString ( response.ToArray () );
        }
        while (!TryGetCompleteResponseLength ( text, out int expectedLength ) || response.Length < expectedLength);

        return text;
    }

    // 2026-12-30: byte-wise read-to-close for the keep-alive follow-up response;
    // buffered reads raced the managed HttpListener body flush on Linux CI.
    private static async Task<string> ReadUntilClosedBytewiseAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1 ];

        try {
            while (true) {
                int read = await stream.ReadAsync ( buffer, timeout.Token );
                if (read == 0)
                    return Encoding.ASCII.GetString ( response.ToArray () );

                response.Write ( buffer, 0, read );
            }
        }
        catch (IOException) {
            return Encoding.ASCII.GetString ( response.ToArray () );
        }
    }

    private static bool TryGetCompleteResponseLength ( string response, out int totalLength ) {
        totalLength = 0;
        int headerEnd = response.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        if (headerEnd < 0)
            return false;

        int contentLength = 0;
        foreach (string line in response [ ..headerEnd ].Split ( "\r\n" ) ) {
            if (line.StartsWith ( "Content-Length:", StringComparison.OrdinalIgnoreCase ))
                contentLength = int.Parse ( line [ "Content-Length:".Length.. ].Trim () );
        }

        totalLength = headerEnd + 4 + contentLength;
        return true;
    }

    private static void AssertOverflowRejected ( string rawResponse, Exception? observed ) {
        Assert.IsNotNull ( observed, "Writing past the declared Content-Length should throw." );
        Assert.IsInstanceOfType ( observed, typeof ( ProtocolViolationException ), $"Expected ProtocolViolationException, got {observed.GetType().FullName}: {observed.Message}" );
        Assert.IsFalse ( rawResponse.Contains ( "56789", StringComparison.Ordinal ), $"Excess bytes reached the wire. Raw response: {rawResponse}" );
        Assert.IsFalse ( rawResponse.Contains ( "0123456789", StringComparison.Ordinal ), $"Full overflowing body reached the wire. Raw response: {rawResponse}" );
    }

    // 2026-12-31: assert the first declared 100-byte body does not swallow the
    // pipelined /ok response; the connection must be aborted instead.
    private static void AssertUnderflowRejected ( string rawResponse, Exception? observed ) {
        Assert.IsNotNull ( observed, "Closing below the declared Content-Length should throw." );
        Assert.IsInstanceOfType ( observed, typeof ( InvalidOperationException ), $"Expected InvalidOperationException, got {observed.GetType().FullName}: {observed.Message}" );
        StringAssert.Contains ( observed.Message, "Cannot close stream until all bytes are written." );
        int headerEnd = rawResponse.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        // 2026-12-31: inline underflow is rejected before headers are written, so
        // an empty raw response is valid there; stream underflow still sends headers.
        if (headerEnd < 0) {
            Assert.AreEqual ( 0, rawResponse.Length, $"Response without headers should be empty. Raw response: {rawResponse}" );
            return;
        }
        string declaredBody = rawResponse.Substring ( headerEnd + 4, Math.Min ( 100, rawResponse.Length - (headerEnd + 4) ) );
        Assert.IsFalse ( declaredBody.Contains ( "HTTP/1.1 200", StringComparison.Ordinal ), $"Next response was consumed as the underflowed body. Raw response: {rawResponse}" );
    }

    private static async Task<string> SendPipelinedUnderflowAndReadAsync ( HttpServerHostContext host, string path ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var client = new TcpClient ();
        using var timeout = new CancellationTokenSource ( IoTimeout );
        await ConnectAsync ( client, prefix.Host, prefix.Port, timeout.Token );
        NetworkStream stream = client.GetStream ();
        await WriteAsciiAsync ( stream,
            $"GET {path} HTTP/1.1\r\nHost: {prefix.Host}:{prefix.Port}\r\n\r\n" +
            $"GET /ok HTTP/1.1\r\nHost: {prefix.Host}:{prefix.Port}\r\nConnection: close\r\n\r\n",
            timeout.Token );
        return await ReadUntilClosedAsync ( stream, timeout.Token );
    }

    private static async Task AssertServerHealthyAsync ( HttpServerHostContext host ) {
        using var client = TestHost.CreateClient ( host );
        using HttpResponseMessage response = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
    }

    private sealed class DelegateHandler ( Func<HttpHostContext, Task> onContext ) : HttpHostHandler {
        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            return onContext ( context );
        }
    }

    private sealed class CapturingExceptionHandler : HttpServerHandler {
        private readonly TaskCompletionSource<Exception> exceptionSource = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public Task<Exception> ExceptionTask => exceptionSource.Task;

        protected override void OnException ( Exception exception ) {
            exceptionSource.TrySetResult ( exception );
        }
    }

    // 2026-12-31: seekable stream that advertises 100 bytes but only yields the
    // supplied payload, to drive the StreamContent underflow path.
    private sealed class ShortStream ( byte [] payload, long declaredLength ) : Stream {
        private readonly MemoryStream inner = new ( payload );

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => declaredLength;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush () { }
        public override int Read ( byte [] buffer, int offset, int count ) => inner.Read ( buffer, offset, count );
        public override int Read ( Span<byte> buffer ) => inner.Read ( buffer );
        public override long Seek ( long offset, SeekOrigin origin ) => inner.Seek ( offset, origin );
        public override void SetLength ( long value ) => throw new NotSupportedException ();
        public override void Write ( byte [] buffer, int offset, int count ) => throw new NotSupportedException ();
    }
}
