// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   ExpectUnsupportedDefaultTests.cs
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

/// <summary>
/// Regression tests for SISK-EXPECT-DEFAULT-417-001: on the Default (HTTP.sys) engine,
/// an Expect field that is not exactly "100-continue" (list, duplicate headers, parameters
/// or unknown member) left HTTP.sys waiting for the request body without sending 100
/// Continue or a final response. The server now answers 417 immediately, before routing.
/// </summary>
[TestClass]
public sealed class ExpectUnsupportedDefaultTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [TestMethod]
    public async Task ListExpect_WithDeclaredBody_Returns417AndClosesWithoutRunningHandler () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        // Only headers are sent: the server must answer 417 without waiting for the body.
        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue, something-else\r\nContent-Length: 5\r\n\r\n" );

        string response = await ReadUntilClosedAsync ( stream );

        StringAssert.Contains ( response, "HTTP/1.1 417" );
        StringAssert.Contains ( response, "Connection: close" );
        Assert.AreEqual ( 0, invocation.Count );
    }

    [TestMethod]
    public async Task DuplicateExpectHeaders_WithDeclaredBody_Returns417AndCloses () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue\r\nExpect: something-else\r\nContent-Length: 5\r\n\r\n" );

        string response = await ReadUntilClosedAsync ( stream );

        StringAssert.Contains ( response, "HTTP/1.1 417" );
        StringAssert.Contains ( response, "Connection: close" );
        Assert.AreEqual ( 0, invocation.Count );
    }

    [TestMethod]
    public async Task UnknownExpect_WithZeroLengthBody_Returns417AndKeepsConnectionAlive () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: something-else\r\nContent-Length: 0\r\n\r\n" );

        string firstResponse = await ReadHttpResponseAsync ( stream );
        StringAssert.Contains ( firstResponse, "HTTP/1.1 417" );
        Assert.AreEqual ( 0, invocation.Count );

        await WriteAsciiAsync ( stream,
            "GET /ok HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nConnection: close\r\n\r\n" );

        string secondResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( secondResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( secondResponse, "ok" );
        Assert.AreEqual ( 1, invocation.Count );
    }

    [TestMethod]
    public async Task DuplicateExactExpectHeaders_WithDeclaredBody_CompletesWithoutHanging () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue\r\nExpect: 100-continue\r\nContent-Length: 5\r\nConnection: close\r\n\r\n" );

        // 2026-12-31: the contract is "complete without hanging", with the outcome
        // depending on the Default host. On Windows, HTTP.sys joins the duplicate
        // headers ("100-continue, 100-continue"), so the 417 check fires and the handler
        // must not run. On Linux, the managed HttpListener keeps only the first Expect
        // value ("100-continue") and sends 100 Continue; the body is then read normally
        // and echoed. Either completed outcome satisfies the contract.
        string firstResponse = await ReadUntilHeaderEndAsync ( stream );

        if (firstResponse.Contains ( "HTTP/1.1 417", StringComparison.Ordinal )) {
            StringAssert.Contains ( firstResponse, "Connection: close" );
            Assert.AreEqual ( 0, invocation.Count );
            return;
        }

        StringAssert.Contains ( firstResponse, "HTTP/1.1 100 Continue" );
        await WriteAsciiAsync ( stream, "Hello" );

        string finalResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( finalResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( finalResponse, "Hello" );
        Assert.AreEqual ( 1, invocation.Count );
    }

    [TestMethod]
    public async Task ParameterizedExpect_WithDeclaredBody_Returns417AndCloses () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue;foo=bar\r\nContent-Length: 5\r\n\r\n" );

        string response = await ReadUntilClosedAsync ( stream );

        StringAssert.Contains ( response, "HTTP/1.1 417" );
        StringAssert.Contains ( response, "Connection: close" );
        Assert.AreEqual ( 0, invocation.Count );
    }

    [TestMethod]
    public async Task ExactExpectContinue_OnDefaultEngine_StillSends100AndKeepsAlive () {
        AssertDefaultEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\n" );

        string interim = await ReadUntilHeaderEndAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, "Hello" );

        string finalResponse = await ReadHttpResponseAsync ( stream );
        StringAssert.Contains ( finalResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( finalResponse, "Hello" );
        Assert.AreEqual ( 1, invocation.Count );

        await WriteAsciiAsync ( stream,
            "GET /ok HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nConnection: close\r\n\r\n" );

        string secondResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( secondResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( secondResponse, "ok" );
    }

    [TestMethod]
    public async Task ExactExpectContinue_OnCadenteEngine_StillSends100AndReturns200 () {
        AssertCadenteEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue\r\nContent-Length: 5\r\nConnection: close\r\n\r\n" );

        string interim = await ReadUntilHeaderEndAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, "Hello" );

        string finalResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( finalResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( finalResponse, "Hello" );
        Assert.AreEqual ( 1, invocation.Count );
    }

    [TestMethod]
    public async Task ListExpect_OnCadenteEngine_Sends100AndReturns200 () {
        AssertCadenteEngineOnly ();
        using var invocation = new HandlerInvocation ();
        using var host = StartServer ( invocation );

        using var client = await ConnectAsync ( host );
        NetworkStream stream = client.GetStream ();

        await WriteAsciiAsync ( stream,
            "POST /echo HTTP/1.1\r\nHost: " + Authority ( host ) + "\r\nExpect: 100-continue, something-else\r\nContent-Length: 5\r\nConnection: close\r\n\r\n" );

        string interim = await ReadUntilHeaderEndAsync ( stream );
        StringAssert.Contains ( interim, "HTTP/1.1 100 Continue" );

        await WriteAsciiAsync ( stream, "Hello" );

        string finalResponse = await ReadUntilClosedAsync ( stream );
        StringAssert.Contains ( finalResponse, "HTTP/1.1 200" );
        StringAssert.EndsWith ( finalResponse, "Hello" );
        Assert.AreEqual ( 1, invocation.Count );
    }

    private static void AssertDefaultEngineOnly () {
        if (IsCadenteEngine ())
            Assert.Inconclusive ( "The 417 workaround for unsupported Expect values applies only to the Default (HTTP.sys) engine." );
    }

    private static void AssertCadenteEngineOnly () {
        if (!IsCadenteEngine ())
            Assert.Inconclusive ( "This control covers the Cadente engine only; the Default engine has its own Expect controls." );
    }

    private static bool IsCadenteEngine () =>
        string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase );

    private static HttpServerHostContext StartServer ( HandlerInvocation invocation ) {
        return TestHost.Start ( router => {
            router.MapPost ( "/echo", ( HttpRequest request ) => {
                invocation.Increment ();
                byte [] body = request.GetBodyContents ();
                return new HttpResponse ( new ByteArrayContent ( body ) );
            } );
            router.MapGet ( "/ok", ( HttpRequest request ) => {
                invocation.Increment ();
                return new HttpResponse ( new ByteArrayContent ( Encoding.ASCII.GetBytes ( "ok" ) ) );
            } );
        }, config => {
            if (IsCadenteEngine ())
                config.Engine = new CadenteHttpServerEngine ();
        } );
    }

    private static string Authority ( HttpServerHostContext host ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        return $"{prefix.Host}:{prefix.Port}";
    }

    private static async Task<TcpClient> ConnectAsync ( HttpServerHostContext host ) {
        Uri prefix = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var timeout = new CancellationTokenSource ( IoTimeout );
        var client = new TcpClient ();

        try {
            foreach (IPAddress address in await Dns.GetHostAddressesAsync ( prefix.Host, timeout.Token )) {
                try {
                    await client.ConnectAsync ( address, prefix.Port, timeout.Token );
                    return client;
                }
                catch (SocketException) {
                    // Try the next resolved address (the prefix host may resolve to both families).
                }
            }
        }
        catch (OperationCanceledException) {
            client.Dispose ();
            throw;
        }

        client.Dispose ();
        throw new InvalidOperationException ( $"Could not connect to the test host at {prefix.Host}:{prefix.Port}." );
    }

    private static async Task WriteAsciiAsync ( NetworkStream stream, string text ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( text ), timeout.Token );
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1024 ];

        try {
            while (true) {
                int read = await stream.ReadAsync ( buffer, timeout.Token );
                if (read == 0)
                    break;

                response.Write ( buffer, 0, read );
            }
        }
        catch (IOException) {
            // An aborted response may reset the connection instead of closing it gracefully.
        }

        return Encoding.ASCII.GetString ( response.ToArray () );
    }

    // Reads exactly one response (status line, headers and Content-Length body) so a
    // keep-alive server cannot append the next response to this buffer.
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

    private static async Task<string> ReadUntilHeaderEndAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var response = new MemoryStream ();
        byte [] buffer = new byte [ 1 ];
        string text;

        do {
            int read = await stream.ReadAsync ( buffer, timeout.Token );
            Assert.AreNotEqual ( 0, read, "Connection closed before the interim response was received." );
            response.Write ( buffer, 0, read );
            text = Encoding.ASCII.GetString ( response.ToArray () );
        }
        while (!text.EndsWith ( "\r\n\r\n", StringComparison.Ordinal ));

        return text;
    }

    private static bool TryGetCompleteResponseLength ( string response, out int totalLength ) {
        totalLength = 0;
        int headerEnd = response.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        if (headerEnd < 0)
            return false;

        int contentLength = 0;
        foreach (string line in response [ ..headerEnd ].Split ( "\r\n" )) {
            if (line.StartsWith ( "Content-Length:", StringComparison.OrdinalIgnoreCase ))
                contentLength = int.Parse ( line [ "Content-Length:".Length.. ].Trim () );
        }

        totalLength = headerEnd + 4 + contentLength;
        return true;
    }

    private sealed class HandlerInvocation : IDisposable {
        private int count;

        public int Count => Volatile.Read ( ref count );

        public void Increment () => Interlocked.Increment ( ref count );

        public void Dispose () {
        }
    }
}
