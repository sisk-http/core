// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteConnectionCloseStreamTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;

namespace tests.Tests;

[TestClass]
public sealed class CadenteConnectionCloseStreamTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );
    private static readonly byte [] HelloBytes = Encoding.ASCII.GetBytes ( "hello" );

    // 2026-12-31: stream responses serialize headers inside GetResponseStreamAsync,
    // before HttpConnection prepares the connection header. The close must be
    // announced on the wire (RFC 9110 section 7.6.1), not only by closing the socket.
    [TestMethod]
    public async Task ChunkedStream_KeepAliveFalse_EmitsConnectionCloseHeader () {
        var handler = new TestHandler ( async context => {
            context.KeepAlive = false;
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: true );
            await stream.WriteAsync ( HelloBytes );
        } );
        using var host = CreateHost ( handler, out int port );

        string response = await SendAndReadUntilClosedAsync ( port, $"GET / HTTP/1.1\r\nHost: localhost:{port}\r\n\r\n" );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( response, "Transfer-Encoding: chunked" );
        AssertConnectionCloseHeader ( response );
        StringAssert.EndsWith ( response, "5\r\nhello\r\n0\r\n\r\n" );
    }

    [TestMethod]
    public async Task ChunkedStream_RequestConnectionClose_EmitsConnectionCloseHeader () {
        var handler = new TestHandler ( async context => {
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: true );
            await stream.WriteAsync ( HelloBytes );
        } );
        using var host = CreateHost ( handler, out int port );

        string response = await SendAndReadUntilClosedAsync ( port, $"GET / HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( response, "Transfer-Encoding: chunked" );
        AssertConnectionCloseHeader ( response );
        StringAssert.EndsWith ( response, "5\r\nhello\r\n0\r\n\r\n" );
    }

    [TestMethod]
    public async Task FixedStream_KeepAliveFalse_EmitsConnectionCloseHeader () {
        var handler = new TestHandler ( async context => {
            context.KeepAlive = false;
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "5" ) );
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: false );
            await stream.WriteAsync ( HelloBytes );
        } );
        using var host = CreateHost ( handler, out int port );

        string response = await SendAndReadUntilClosedAsync ( port, $"GET / HTTP/1.1\r\nHost: localhost:{port}\r\n\r\n" );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( response, "Content-Length: 5" );
        AssertConnectionCloseHeader ( response );
        StringAssert.EndsWith ( response, "\r\n\r\nhello" );
    }

    [TestMethod]
    public async Task FixedStream_RequestConnectionClose_EmitsConnectionCloseHeader () {
        var handler = new TestHandler ( async context => {
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "5" ) );
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: false );
            await stream.WriteAsync ( HelloBytes );
        } );
        using var host = CreateHost ( handler, out int port );

        string response = await SendAndReadUntilClosedAsync ( port, $"GET / HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( response, "Content-Length: 5" );
        AssertConnectionCloseHeader ( response );
        StringAssert.EndsWith ( response, "\r\n\r\nhello" );
    }

    [TestMethod]
    public async Task ChunkedStream_KeepAlive_OmitsConnectionCloseAndReusesConnection () {
        var handler = new TestHandler ( async context => {
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: true );
            await stream.WriteAsync ( HelloBytes );
        } );
        using var host = CreateHost ( handler, out int port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using NetworkStream stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( $"GET /first HTTP/1.1\r\nHost: localhost:{port}\r\n\r\n" ), ioCts.Token );
        string firstResponse = await ReadChunkedResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( firstResponse, "HTTP/1.1 200 OK" );
        StringAssert.Contains ( firstResponse, "Transfer-Encoding: chunked" );
        Assert.IsFalse ( HasConnectionCloseHeader ( firstResponse ), $"Keep-alive response must not announce close. Raw response: {firstResponse}" );
        StringAssert.EndsWith ( firstResponse, "5\r\nhello\r\n0\r\n\r\n" );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( $"GET /second HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );
        string secondResponse = await ReadUntilClosedAsync ( stream, ioCts.Token );
        StringAssert.Contains ( secondResponse, "HTTP/1.1 200 OK" );
        AssertConnectionCloseHeader ( secondResponse );
        StringAssert.EndsWith ( secondResponse, "5\r\nhello\r\n0\r\n\r\n" );
    }

    private static HttpHost CreateHost ( HttpHostHandler handler, out int port ) {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        port = ((IPEndPoint) listener.LocalEndpoint).Port;
        listener.Stop ();

        var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) { Handler = handler };
        host.Start ();
        return host;
    }

    private static async Task<string> SendAndReadUntilClosedAsync ( int port, string request ) {
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using NetworkStream stream = client.GetStream ();
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( request ), ioCts.Token );
        return await ReadUntilClosedAsync ( stream, ioCts.Token );
    }

    private static async Task<string> ReadChunkedResponseAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        while (true) {
            int read = await stream.ReadAsync ( buffer, cancellationToken );
            Assert.AreNotEqual ( 0, read, "Connection closed before the chunked terminator." );
            response.Write ( buffer, 0, read );

            string text = Encoding.ASCII.GetString ( response.ToArray () );
            if (text.EndsWith ( "0\r\n\r\n", StringComparison.Ordinal ))
                return text;
        }
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        while (true) {
            int read = await stream.ReadAsync ( buffer, cancellationToken );
            if (read == 0)
                return Encoding.ASCII.GetString ( response.ToArray () );

            response.Write ( buffer, 0, read );
        }
    }

    private static bool HasConnectionCloseHeader ( string response ) {
        int headerEnd = response.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        string headers = headerEnd >= 0 ? response [ ..headerEnd ] : response;
        return headers.Contains ( "Connection: close", StringComparison.OrdinalIgnoreCase );
    }

    private static void AssertConnectionCloseHeader ( string response ) {
        Assert.IsTrue ( HasConnectionCloseHeader ( response ), $"Response must announce Connection: close. Raw response: {response}" );
    }

    private sealed class TestHandler ( Func<HttpHostContext, Task> onContext ) : HttpHostHandler {
        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) => onContext ( context );
    }
}
