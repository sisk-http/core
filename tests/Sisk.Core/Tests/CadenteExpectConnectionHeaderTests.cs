// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteExpectConnectionHeaderTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;

namespace tests.Tests;

[TestClass]
public sealed class CadenteExpectConnectionHeaderTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [TestMethod]
    public async Task Expect100ContinuePlusUnknownExpectation_HandlerReadsBody_Receives100AndKeepsAlive () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"POST /echo HTTP/1.1\r\nHost: localhost:{port}\r\n" +
            "Expect: 100-continue\r\n" +
            "Expect: foo\r\n" +
            "Content-Length: 5\r\n\r\n" ), ioCts.Token );

        string interim = await ReadUntilMarkerAsync ( stream, "100 Continue", ioCts.Token );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            "Hello" +
            $"GET /after HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );

        string response = interim + await ReadUntilClosedAsync ( stream, ioCts.Token );
        AssertResponseOrder ( response, "echo-Hello", "response-after" );
    }

    [TestMethod]
    public async Task ConnectionCloseThenKeepAlive_Http11_ClosesConnection () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"GET /a HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\nConnection: keep-alive\r\n\r\n" );

        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "response-a" );
    }

    [TestMethod]
    public async Task ConnectionKeepAliveThenClose_Http11_ClosesConnection () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"GET /a HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: keep-alive\r\nConnection: close\r\n\r\n" );

        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "response-a" );
    }

    [TestMethod]
    public async Task ConnectionKeepAlive_Http11_KeepsConnectionAlive () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /a HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: keep-alive\r\n\r\n" ), ioCts.Token );
        string firstResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( firstResponse, "response-a" );
        AssertNoConnectionCloseHeader ( firstResponse );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /b HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );
        string secondResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( secondResponse, "response-b" );
        await AssertConnectionClosedAsync ( stream, ioCts.Token );
    }

    [TestMethod]
    public async Task ConnectionFoo_Http10_ClosesConnection () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"GET /a HTTP/1.0\r\nHost: localhost:{port}\r\nConnection: foo\r\n\r\n" );

        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "response-a" );
    }

    [TestMethod]
    public async Task ConnectionKeepAlive_Http10_KeepsConnectionAlive () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /a HTTP/1.0\r\nHost: localhost:{port}\r\nConnection: keep-alive\r\n\r\n" ), ioCts.Token );
        string firstResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( firstResponse, "response-a" );
        AssertNoConnectionCloseHeader ( firstResponse );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /b HTTP/1.0\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );
        string secondResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( secondResponse, "response-b" );
        await AssertConnectionClosedAsync ( stream, ioCts.Token );
    }

    [TestMethod]
    public async Task ConnectionCloseThenKeepAlive_Http10_ClosesConnection () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"GET /a HTTP/1.0\r\nHost: localhost:{port}\r\nConnection: close\r\nConnection: keep-alive\r\n\r\n" );

        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "response-a" );
    }

    [TestMethod]
    public async Task Expect100Continue_Http10_IsIgnored () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"POST /echo HTTP/1.0\r\nHost: localhost:{port}\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\nHello" );

        Assert.IsFalse ( response.Contains ( "100 Continue", StringComparison.Ordinal ), $"HTTP/1.0 request must not receive 100 Continue. Raw response: {response}" );
        StringAssert.Contains ( response, "echo-Hello" );
    }

    [TestMethod]
    public async Task Expect100Continue_HandlerIgnoresBody_RespondsConnectionCloseWithout100 () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"POST /ignore HTTP/1.1\r\nHost: localhost:{port}\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\nHello" );

        Assert.IsFalse ( response.Contains ( "100 Continue", StringComparison.Ordinal ), $"Handler that ignores the body must not receive 100 Continue. Raw response: {response}" );
        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "ignored" );
    }

    [TestMethod]
    public async Task Expect100Continue_HandlerReadsBody_KeepsAlive () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"POST /echo HTTP/1.1\r\nHost: localhost:{port}\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\n" ), ioCts.Token );

        string interim = await ReadUntilMarkerAsync ( stream, "100 Continue", ioCts.Token );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( "Hello" ), ioCts.Token );
        string finalResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( finalResponse, "echo-Hello" );
        AssertNoConnectionCloseHeader ( finalResponse );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /after HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );
        string afterResponse = await ReadHttpResponseAsync ( stream, ioCts.Token );
        StringAssert.Contains ( afterResponse, "response-after" );
        await AssertConnectionClosedAsync ( stream, ioCts.Token );
    }

    [TestMethod]
    public async Task Expect100ContinueTwice_Receives100 () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );

        string response = await SendAndReadAsync ( port,
            $"POST /echo HTTP/1.1\r\nHost: localhost:{port}\r\nExpect: 100-continue\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\nHello" +
            $"GET /after HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" );

        StringAssert.Contains ( response, "HTTP/1.1 100 Continue" );
        AssertResponseOrder ( response, "echo-Hello", "response-after" );
    }

    [TestMethod]
    public async Task StandaloneWriteInlineContent_RequestConnectionClose_SendsConnectionCloseHeader () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /a HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), ioCts.Token );

        string response = await ReadHttpResponseAsync ( stream, ioCts.Token );
        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "response-a" );
        await AssertConnectionClosedAsync ( stream, ioCts.Token );
    }

    [TestMethod]
    public async Task StandaloneWriteInlineContent_ExpectHandlerIgnoresBody_SendsConnectionCloseWithout100 () {
        int port = GetFreePort ();
        using var host = CreateHost ( port );
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );
        await using var stream = client.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"POST /ignore HTTP/1.1\r\nHost: localhost:{port}\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\n" ), ioCts.Token );

        string response = await ReadHttpResponseAsync ( stream, ioCts.Token );
        Assert.IsFalse ( response.Contains ( "100 Continue", StringComparison.Ordinal ), $"Handler that ignores the body must not receive 100 Continue. Raw response: {response}" );
        AssertConnectionCloseHeader ( response );
        StringAssert.Contains ( response, "ignored" );
        await AssertConnectionClosedAsync ( stream, ioCts.Token );
    }

    private static HttpHost CreateHost ( int port ) {
        var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new ExpectConnectionHandler ()
        };
        host.Start ();
        return host;
    }

    private static async Task<string> SendAndReadAsync ( int port, string request ) {
        using var client = new TcpClient ();
        using var ioCts = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

        await using var stream = client.GetStream ();
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( request ), ioCts.Token );
        return await ReadUntilClosedAsync ( stream, ioCts.Token );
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

    private static async Task<string> ReadUntilMarkerAsync ( NetworkStream stream, string marker, CancellationToken cancellationToken ) {
        var received = new StringBuilder ();
        byte [] buffer = new byte [ 1024 ];

        while (!received.ToString ().Contains ( marker, StringComparison.Ordinal )) {
            int read = await stream.ReadAsync ( buffer, cancellationToken );
            if (read == 0)
                break;

            received.Append ( Encoding.ASCII.GetString ( buffer, 0, read ) );
        }

        return received.ToString ();
    }

    private static async Task<string> ReadHttpResponseAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        var received = new StringBuilder ();
        byte [] buffer = new byte [ 1024 ];

        while (true) {
            int read = await stream.ReadAsync ( buffer, cancellationToken );
            if (read == 0)
                return received.ToString ();

            received.Append ( Encoding.ASCII.GetString ( buffer, 0, read ) );
            string text = received.ToString ();
            int headerEnd = text.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );

            if (headerEnd < 0)
                continue;

            int bodyStart = headerEnd + 4;
            int contentLength = ParseContentLength ( text [ ..headerEnd ] );

            if (text.Length - bodyStart >= contentLength)
                return text [ ..(bodyStart + contentLength) ];
        }
    }

    private static int ParseContentLength ( string headerBlock ) {
        foreach (string line in headerBlock.Split ( "\r\n" )) {
            if (line.StartsWith ( "Content-Length:", StringComparison.OrdinalIgnoreCase ) &&
                int.TryParse ( line [ "Content-Length:".Length.. ].Trim (), out int contentLength )) {
                return contentLength;
            }
        }

        return 0;
    }

    private static async Task AssertConnectionClosedAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        byte [] buffer = new byte [ 1 ];
        int read = await stream.ReadAsync ( buffer, cancellationToken );
        Assert.AreEqual ( 0, read, "Expected the server to close the connection." );
    }

    private static void AssertConnectionCloseHeader ( string response ) {
        Assert.IsTrue ( response.Contains ( "Connection: close", StringComparison.OrdinalIgnoreCase ), $"Expected a Connection: close response header. Raw response: {response}" );
    }

    private static void AssertNoConnectionCloseHeader ( string response ) {
        Assert.IsFalse ( response.Contains ( "Connection: close", StringComparison.OrdinalIgnoreCase ), $"Expected no Connection: close response header. Raw response: {response}" );
    }

    private static void AssertResponseOrder ( string response, params string [] bodies ) {
        int previousIndex = -1;
        foreach (string body in bodies) {
            int index = response.IndexOf ( body, StringComparison.Ordinal );
            Assert.IsTrue ( index > previousIndex, $"Response body '{body}' was missing or out of order. Raw response: {response}" );
            previousIndex = index;
        }
    }

    private static int GetFreePort () {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }

    private sealed class ExpectConnectionHandler : HttpHostHandler {
        public override async Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            CancellationToken disconnect = context.Client.DisconnectToken;
            byte [] body;

            if (context.Request.Path == "/echo") {
                using var bodyBuffer = new MemoryStream ();
                await context.Request.GetRequestStream ().CopyToAsync ( bodyBuffer, disconnect );
                body = Encoding.ASCII.GetBytes ( $"echo-{Encoding.ASCII.GetString ( bodyBuffer.ToArray () )}" );
            }
            else if (context.Request.Path == "/ignore") {
                body = Encoding.ASCII.GetBytes ( "ignored" );
            }
            else {
                body = Encoding.ASCII.GetBytes ( $"response-{context.Request.Path [ 1.. ]}" );
            }

            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", body.Length.ToString () ) );
            await context.Response.WriteInlineContentAsync ( body, disconnect );
        }
    }
}
