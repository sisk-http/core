// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteSecurityTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Sisk.Cadente;
using Sisk.Core.Helpers;

namespace tests.Tests;

[TestClass]
public sealed class CadenteSecurityTests {
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromMilliseconds ( 200 );
    private static readonly TimeSpan CloseWaitTimeout = TimeSpan.FromSeconds ( 2 );

    [TestMethod]
    public async Task HeaderParsingTimeout_ClosesIdleConnection () {
        int port = GetFreePort ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new EmptyHandler ()
        };
        host.TimeoutManager.HeaderParsingTimeout = HeaderTimeout;
        host.TimeoutManager.ClientReadTimeout = TimeSpan.FromSeconds ( 5 );
        host.Start ();

        using var client = new TcpClient ();
        using var connectCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, connectCts.Token );

        await using var stream = client.GetStream ();
        bool closed = await WaitUntilClosedAsync ( stream, CloseWaitTimeout );

        Assert.IsTrue ( closed, "Cadente should close an idle connection when header parsing exceeds HeaderParsingTimeout." );
    }

    [TestMethod]
    public async Task SecureConnectionState_IsSetForTlsConnections () {
        int port = GetFreePort ();
        var handler = new SecureStateHandler ();
        using var certificate = CertificateHelper.CreateDevelopmentCertificate ( "localhost" );
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler,
            HttpsOptions = new HttpsOptions ( certificate )
        };
        host.TimeoutManager.SslHandshakeTimeout = TimeSpan.FromSeconds ( 5 );
        host.Start ();

        using var client = new TcpClient ();
        using var connectCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, connectCts.Token );

        await using var sslStream = new SslStream (
            client.GetStream (),
            leaveInnerStreamOpen: false,
            userCertificateValidationCallback: static ( _, _, _, _ ) => true );

        using var sslCts = new CancellationTokenSource ( CloseWaitTimeout );
        await sslStream.AuthenticateAsClientAsync ( new SslClientAuthenticationOptions {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, sslCts.Token );

        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"GET / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "Connection: close\r\n" +
            "\r\n" );
        await sslStream.WriteAsync ( requestBytes, sslCts.Token );
        await sslStream.FlushAsync ( sslCts.Token );

        bool isSecure = await handler.SecureState.Task.WaitAsync ( CloseWaitTimeout );

        Assert.IsTrue ( isSecure, "Cadente should expose TLS transport state independently of client certificates." );
    }

    [TestMethod]
    public async Task HttpsListener_RedirectsPlainHttpRequest () {
        int port = GetFreePort ();
        using var certificate = CertificateHelper.CreateDevelopmentCertificate ( "localhost" );
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new EmptyHandler (),
            HttpsOptions = new HttpsOptions ( certificate )
        };
        host.TimeoutManager.SslHandshakeTimeout = CloseWaitTimeout;
        host.Start ();

        using var client = new TcpClient ();
        using var connectCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, connectCts.Token );

        await using var stream = client.GetStream ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"GET /hello?x=1 HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "Connection: close\r\n" +
            "\r\n" );
        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        using var responseBuffer = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];
        while (true) {
            int read = await stream.ReadAsync ( buffer, ioCts.Token );
            if (read == 0)
                break;

            responseBuffer.Write ( buffer, 0, read );
        }

        string response = Encoding.ASCII.GetString ( responseBuffer.ToArray () );

        StringAssert.StartsWith ( response, "HTTP/1.1 301 Moved Permanently" );
        StringAssert.Contains ( response, $"Location: https://localhost:{port}/hello?x=1" );

        int headerEnd = response.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        Assert.IsTrue ( headerEnd > 0, "Response should terminate headers with CRLF CRLF." );

        string [] headerLines = response [ ..headerEnd ].Split ( "\r\n" );
        for (int i = 1; i < headerLines.Length; i++) {
            StringAssert.Contains ( headerLines [ i ], ":" );
        }
    }

    [TestMethod]
    public async Task HttpsListener_OversizedPlainHttpRequest_RespondsWithSingle431 () {
        int port = GetFreePort ();
        using var certificate = CertificateHelper.CreateDevelopmentCertificate ( "localhost" );
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new EmptyHandler (),
            HttpsOptions = new HttpsOptions ( certificate )
        };
        host.TimeoutManager.SslHandshakeTimeout = CloseWaitTimeout;
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            "GET / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            $"X-Large: {new string ( 'a', 9000 )}\r\n" +
            "\r\n" );
        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        using var responseBuffer = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];
        try {
            int read;
            while ((read = await stream.ReadAsync ( buffer, ioCts.Token )) > 0) {
                responseBuffer.Write ( buffer, 0, read );
            }
        }
        catch (IOException) {
        }

        string response = Encoding.ASCII.GetString ( responseBuffer.ToArray () );

        StringAssert.StartsWith ( response, "HTTP/1.1 431" );
        Assert.AreEqual ( -1, response.IndexOf ( "HTTP/1.1 ", 1, StringComparison.Ordinal ), "Only one response must be written." );
    }

    [TestMethod]
    public async Task FixedLengthResponseStream_WithoutWrite_FlushesHeadersBeforeKeepAliveRead () {
        int port = GetFreePort ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new HeaderOnlyStreamHandler ()
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"GET / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "\r\n" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        string firstResponse = await ReadHeadersAsync ( stream, ioCts.Token );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        string secondResponse = await ReadHeadersAsync ( stream, ioCts.Token );

        StringAssert.StartsWith ( firstResponse, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( firstResponse, "Content-Length: 0" );
        StringAssert.StartsWith ( secondResponse, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( secondResponse, "Content-Length: 0" );
    }

    [TestMethod]
    public async Task DisconnectToken_IsCanceledWhenBodyReadDetectsClientDisconnect () {
        int port = GetFreePort ();
        var handler = new DisconnectTokenBodyReadHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"POST / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            $"Content-Length: 16\r\n" +
            "\r\n" +
            "partial" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );
        client.Close ();

        bool tokenCanceled = await handler.DisconnectTokenCanceled.Task.WaitAsync ( CloseWaitTimeout );

        Assert.IsTrue ( tokenCanceled, "Cadente should cancel DisconnectToken when a request body read detects that the client disconnected." );
    }

    [DataTestMethod]
    [DataRow ( "gzip", "Hello" )]
    [DataRow ( "deflate", "Hello" )]
    [DataRow ( "br", "Hello" )]
    [DataRow ( "gzip, chunked", "5\r\nHello\r\n0\r\n\r\n" )]
    [DataRow ( "chunked, gzip", "5\r\nHello\r\n0\r\n\r\n" )]
    [DataRow ( "chunked, chunked", "5\r\nHello\r\n0\r\n\r\n" )]
    public async Task TransferEncoding_RejectsUnsupportedCodingsBeforeHandler ( string transferEncoding, string body ) {
        int port = GetFreePort ();
        var handler = new ContextInvocationHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"POST / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            $"Transfer-Encoding: {transferEncoding}\r\n" +
            "Connection: close\r\n" +
            "\r\n" +
            body );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );
        client.Client.Shutdown ( SocketShutdown.Send );

        string response = await ReadHeadersAsync ( stream, ioCts.Token );

        Assert.IsFalse ( handler.ContextCreated.Task.IsCompleted, "Unsupported Transfer-Encoding values must be rejected before user handlers run." );
        Assert.IsTrue (
            response.Length == 0 ||
            response.StartsWith ( "HTTP/1.1 4", StringComparison.Ordinal ) ||
            response.StartsWith ( "HTTP/1.1 5", StringComparison.Ordinal ),
            $"Unsupported Transfer-Encoding values must not produce a successful response. Response: {response}" );
    }

    [DataTestMethod]
    [DataRow ( "GET", "/admin\u0080x" )]
    [DataRow ( "GET", "/admin\u001bx" )]
    [DataRow ( "GET", "/admin\nx" )]
    [DataRow ( "GET", "/admin\0x" )]
    [DataRow ( "GET", "/admin\u007fx" )]
    [DataRow ( "G\u0001T", "/" )]
    [DataRow ( "G@T", "/" )]
    [DataRow ( "GET\u0080", "/" )]
    public async Task InvalidRequestLineBytes_AreRejectedBeforeHandler ( string method, string target ) {
        int port = GetFreePort ();
        var handler = new ContextInvocationHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.Latin1.GetBytes (
            $"{method} {target} HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "Connection: close\r\n" +
            "\r\n" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        string response = await ReadHeadersAsync ( stream, ioCts.Token );

        Assert.IsFalse ( handler.ContextCreated.Task.IsCompleted, "Invalid request lines must be rejected before user handlers run." );
        Assert.IsFalse ( response.StartsWith ( "HTTP/1.1 2", StringComparison.Ordinal ), $"Invalid request lines must not produce a successful response. Response: {response}" );
    }

    [TestMethod]
    public async Task OversizedHeaderBlock_RespondsWith431 () {
        int port = GetFreePort ();
        var handler = new ContextInvocationHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            "GET / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            $"X-Large: {new string ( 'a', 9000 )}\r\n" +
            "\r\n" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        string response = await ReadHeadersAsync ( stream, ioCts.Token );

        Assert.IsFalse ( handler.ContextCreated.Task.IsCompleted, "Oversized header blocks must be rejected before user handlers run." );
        StringAssert.StartsWith ( response, "HTTP/1.1 431" );
    }

    [DataTestMethod]
    [DataRow ( "GET", "/a?b=c%20d" )]
    [DataRow ( "get", "/" )]
    [DataRow ( "M-SEARCH", "/" )]
    public async Task ValidRequestLine_StillReachesHandler ( string method, string target ) {
        int port = GetFreePort ();
        var handler = new ContextInvocationHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"{method} {target} HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "Connection: close\r\n" +
            "\r\n" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        await handler.ContextCreated.Task.WaitAsync ( CloseWaitTimeout );
    }

    [TestMethod]
    public async Task ContentEncoding_DoesNotAffectRequestFraming () {
        int port = GetFreePort ();
        var handler = new ContentEncodingCaptureHandler ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"POST / HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "Content-Encoding: gzip\r\n" +
            "Content-Length: 5\r\n" +
            "Connection: close\r\n" +
            "\r\n" +
            "Hello" );

        await stream.WriteAsync ( requestBytes, ioCts.Token );
        await stream.FlushAsync ( ioCts.Token );

        CapturedRequest captured = await handler.Captured.Task.WaitAsync ( CloseWaitTimeout );
        string response = await ReadHeadersAsync ( stream, ioCts.Token );

        Assert.AreEqual ( 5, captured.ContentLength );
        Assert.AreEqual ( "Hello", captured.Body );
        Assert.AreEqual ( "gzip", captured.ContentEncoding );
        StringAssert.StartsWith ( response, "HTTP/1.1 200 OK" );
    }

    [DataTestMethod]
    [DataRow ( "Content-Length: 5", "Hi" )]
    [DataRow ( "Transfer-Encoding: chunked", "1\r" )]
    [DataRow ( "Transfer-Encoding: chunked", "1\r\nA\r" )]
    [DataRow ( "Transfer-Encoding: chunked", "0\r\nX-Test: value\r" )]
    public async Task BodyDrainTimeout_ClosesConnectionWithStalledBody ( string framing, string bodyPrefix ) {
        int port = GetFreePort ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new ContextInvocationHandler ()
        };
        host.TimeoutManager.BodyDrainTimeout = HeaderTimeout;
        host.TimeoutManager.ClientReadTimeout = TimeSpan.FromSeconds ( 10 );
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"POST / HTTP/1.1\r\nHost: localhost:{port}\r\n{framing}\r\n\r\n{bodyPrefix}" );
        await stream.WriteAsync ( requestBytes, ioCts.Token );

        string response = await ReadHeadersAsync ( stream, ioCts.Token );
        StringAssert.StartsWith ( response, "HTTP/1.1 200 OK" );
        Assert.IsTrue ( await WaitUntilClosedAsync ( stream, CloseWaitTimeout ),
            "A stalled body must be bounded by BodyDrainTimeout, not ClientReadTimeout." );
    }

    [DataTestMethod]
    [DataRow ( "Content-Length: 1", "", "A", "A" )]
    [DataRow ( "Transfer-Encoding: chunked", "1\r", "\nA\r\n0\r\n\r\n", "A" )]
    [DataRow ( "Transfer-Encoding: chunked", "1\r\nA\r", "\n0\r\n\r\n", "A" )]
    [DataRow ( "Transfer-Encoding: chunked", "0\r\nX-Test: value\r", "\n\r\n", "" )]
    public async Task BodyRead_CallerCancellationDoesNotDisconnectAndCanResume ( string framing, string bodyPrefix, string bodySuffix, string expectedBody ) {
        int port = GetFreePort ();
        using var readCancellation = new CancellationTokenSource ();
        var handler = new CanceledBodyReadHandler ( readCancellation.Token );
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = handler
        };
        host.TimeoutManager.ClientReadTimeout = TimeSpan.FromSeconds ( 10 );
        host.Start ();

        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( CloseWaitTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();
        byte [] requestBytes = Encoding.ASCII.GetBytes (
            $"POST / HTTP/1.1\r\nHost: localhost:{port}\r\n{framing}\r\n\r\n{bodyPrefix}" );
        await stream.WriteAsync ( requestBytes, ioCts.Token );

        try {
            await handler.ReadPending.Task.WaitAsync ( CloseWaitTimeout );
            readCancellation.Cancel ();
            bool disconnected = await handler.Canceled.Task.WaitAsync ( CloseWaitTimeout );
            Assert.IsFalse ( disconnected, "Canceling a caller's read must not signal a client disconnect." );

            await stream.WriteAsync ( Encoding.ASCII.GetBytes ( bodySuffix ), ioCts.Token );
            handler.Resume.TrySetResult ( true );
            string body = await handler.Body.Task.WaitAsync ( CloseWaitTimeout );
            Assert.AreEqual ( expectedBody, body );
            StringAssert.StartsWith ( await ReadHeadersAsync ( stream, ioCts.Token ), "HTTP/1.1 200 OK" );
        }
        finally {
            handler.Resume.TrySetResult ( true );
        }
    }

    private static int GetFreePort () {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();

        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }

    private static async Task<string> ReadHeadersAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        using var responseBuffer = new MemoryStream ();
        byte [] buffer = new byte [ 256 ];

        while (true) {
            int read = await stream.ReadAsync ( buffer, cancellationToken );
            if (read == 0)
                break;

            responseBuffer.Write ( buffer, 0, read );
            string response = Encoding.ASCII.GetString ( responseBuffer.ToArray () );
            if (response.Contains ( "\r\n\r\n", StringComparison.Ordinal ))
                return response;
        }

        return Encoding.ASCII.GetString ( responseBuffer.ToArray () );
    }

    private static async Task<bool> WaitUntilClosedAsync ( NetworkStream stream, TimeSpan timeout ) {
        byte [] buffer = new byte [ 1 ];

        try {
            int read = await stream.ReadAsync ( buffer ).AsTask ().WaitAsync ( timeout );
            return read == 0;
        }
        catch (TimeoutException) {
            return false;
        }
        catch (IOException) {
            return true;
        }
        catch (SocketException) {
            return true;
        }
        catch (ObjectDisposedException) {
            return true;
        }
    }

    private sealed class CanceledBodyReadHandler ( CancellationToken cancellationToken ) : HttpHostHandler {
        public TaskCompletionSource<bool> ReadPending { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );
        public TaskCompletionSource<bool> Canceled { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );
        public TaskCompletionSource<bool> Resume { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );
        public TaskCompletionSource<string> Body { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override async Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            Stream body = context.Request.GetRequestStream ();
            using var captured = new MemoryStream ();
            byte [] buffer = new byte [ 16 ];

            try {
                while (true) {
                    ValueTask<int> pendingRead = body.ReadAsync ( buffer.AsMemory (), cancellationToken );
                    if (!pendingRead.IsCompleted)
                        ReadPending.TrySetResult ( true );

                    int read = await pendingRead;
                    if (read == 0)
                        break;

                    captured.Write ( buffer, 0, read );
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                Canceled.TrySetResult ( context.Client.DisconnectToken.IsCancellationRequested );
                await Resume.Task;
                await body.CopyToAsync ( captured );
                Body.TrySetResult ( Encoding.ASCII.GetString ( captured.ToArray () ) );
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );
        }
    }

    private sealed class EmptyHandler : HttpHostHandler { }

    private sealed class SecureStateHandler : HttpHostHandler {
        public TaskCompletionSource<bool> SecureState { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            SecureState.TrySetResult ( context.Client.IsSecureConnection );
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );
            return Task.CompletedTask;
        }
    }

    private sealed class HeaderOnlyStreamHandler : HttpHostHandler {
        public override async Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );
            _ = await context.Response.GetResponseStreamAsync ( chunked: false );
        }
    }

    private sealed class ContextInvocationHandler : HttpHostHandler {
        public TaskCompletionSource<bool> ContextCreated { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            ContextCreated.TrySetResult ( true );
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );
            return Task.CompletedTask;
        }
    }

    private sealed class ContentEncodingCaptureHandler : HttpHostHandler {
        public TaskCompletionSource<CapturedRequest> Captured { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            using var bodyBuffer = new MemoryStream ();
            context.Request.GetRequestStream ().CopyTo ( bodyBuffer );

            string? contentEncoding = null;
            foreach (HttpHeader header in context.Request.Headers) {
                if (header.Name.Equals ( "Content-Encoding", StringComparison.OrdinalIgnoreCase )) {
                    contentEncoding = header.Value;
                    break;
                }
            }

            Captured.TrySetResult ( new CapturedRequest (
                context.Request.ContentLength,
                Encoding.ASCII.GetString ( bodyBuffer.ToArray () ),
                contentEncoding ) );
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );

            return Task.CompletedTask;
        }
    }

    private sealed record CapturedRequest ( long ContentLength, string Body, string? ContentEncoding );

    private sealed class DisconnectTokenBodyReadHandler : HttpHostHandler {
        public TaskCompletionSource<bool> DisconnectTokenCanceled { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            byte [] buffer = new byte [ 16 ];
            Stream bodyStream = context.Request.GetRequestStream ();

            try {
                while (bodyStream.Read ( buffer, 0, buffer.Length ) > 0) {
                }
            }
            catch (IOException) {
            }
            catch (ObjectDisposedException) {
            }

            DisconnectTokenCanceled.TrySetResult ( context.Client.DisconnectToken.IsCancellationRequested );
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "0" ) );

            return Task.CompletedTask;
        }
    }
}
