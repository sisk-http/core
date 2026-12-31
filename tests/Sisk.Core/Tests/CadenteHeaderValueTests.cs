// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteHeaderValueTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using Sisk.Core.Http.Hosting;

namespace tests.Tests;

/// <summary>
/// Regression tests for header values with leading and/or trailing optional whitespace (OWS).
/// The Cadente parser used to slice the value using the combined leading+trailing trim count,
/// dropping the first characters of the value whenever trailing whitespace was present.
/// The same raw requests are also exercised against the Default engine as a control.
/// </summary>
[TestClass]
public sealed class CadenteHeaderValueTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [TestMethod]
    public async Task Cadente_HeaderValue_TrailingSpace_DoesNotDropLeadingCharacters () {
        string response = await SendToCadenteAsync ( port => (
            $"GET /echo HTTP/1.1\r\nHost:  localhost:{port} \r\nX-Test:  value \r\nConnection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "host" ] = $"localhost:{port}",
                [ "x-test" ] = "value"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    [TestMethod]
    public async Task Cadente_HeaderValue_WhitespaceVariants_AreTrimmedCorrectly () {
        string response = await SendToCadenteAsync ( port => (
            $"GET /echo HTTP/1.1\r\n" +
            $"Host: localhost:{port}\r\n" +
            "X-No-Space: value\r\n" +
            "X-Leading-Only:   value\r\n" +
            "X-Trailing-Only: value \r\n" +
            "X-Trailing-Two:  value  \r\n" +
            "Authorization:  Bearer secret \r\n" +
            "Connection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "x-no-space" ] = "value",
                [ "x-leading-only" ] = "value",
                [ "x-trailing-only" ] = "value",
                [ "x-trailing-two" ] = "value",
                [ "authorization" ] = "Bearer secret"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    [TestMethod]
    public async Task Cadente_CookieHeader_TrailingSpace_PreservesCookie () {
        string response = await SendToCadenteAsync ( port => (
            $"GET /echo HTTP/1.1\r\nHost: localhost:{port}\r\nCookie:  a=1 \r\nConnection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "cookie-a" ] = "1"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task MultipleCookieLines_AreImportedAsSeparateCookies ( bool cadente ) {
        string response = await SendRawAsync ( cadente, port => (
            $"GET /echo HTTP/1.1\r\nHost: localhost:{port}\r\nCookie: a=1\r\nCookie: b=2\r\nConnection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "cookie-a" ] = "1",
                [ "cookie-b" ] = "2"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task SingleCookieLine_WithSemicolons_IsUnchanged ( bool cadente ) {
        string response = await SendRawAsync ( cadente, port => (
            $"GET /echo HTTP/1.1\r\nHost: localhost:{port}\r\nCookie: a=1; b=2\r\nConnection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "cookie-a" ] = "1",
                [ "cookie-b" ] = "2"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task HeaderValue_TrailingSpace_MatchesAcrossEngines ( bool cadente ) {
        string response = await SendRawAsync ( cadente, port => (
            $"GET /echo HTTP/1.1\r\nHost:  localhost:{port} \r\nX-Test:  value \r\nConnection: close\r\n\r\n",
            new Dictionary<string, string> {
                [ "host" ] = $"localhost:{port}",
                [ "x-test" ] = "value"
            } ) );

        StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
    }

    private static async Task<string> SendToCadenteAsync ( Func<int, (string Request, Dictionary<string, string> Expected)> buildRequest ) {
        int port = GetFreePort ();
        using var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) {
            Handler = new EchoHandler ()
        };
        host.Start ();

        (string request, Dictionary<string, string> expected) = buildRequest ( port );
        string response = await SendAndReadAsync ( port, request );
        AssertEchoMatches ( response, expected );
        return response;
    }

    private static async Task<string> SendRawAsync ( bool cadente, Func<int, (string Request, Dictionary<string, string> Expected)> buildRequest ) {
        int port = GetFreePort ();

        // Both engines go through HttpServer so the production HttpRequest (Headers/Cookies) is exercised.
        using var server = CreateServer ( port, cadente );
        await WaitForListeningAsync ( port );
        (string request, Dictionary<string, string> expected) = buildRequest ( port );
        string response = await SendAndReadAsync ( port, request );
        AssertEchoMatches ( response, expected );
        return response;
    }

    private static async Task WaitForListeningAsync ( int port ) {
        // The Default engine binds asynchronously; wait until the port accepts connections (Linux CI race).
        DateTime deadline = DateTime.UtcNow.AddSeconds ( 5 );
        while (DateTime.UtcNow < deadline) {
            try {
                using var probe = new TcpClient ();
                using var cts = new CancellationTokenSource ( TimeSpan.FromMilliseconds ( 250 ) );
                await probe.ConnectAsync ( IPAddress.Loopback, port, cts.Token );
                return;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException) {
                await Task.Delay ( 25 );
            }
        }

        throw new TimeoutException ( $"Server did not start listening on port {port} within 5 seconds." );
    }

    private static HttpServerHostContext CreateServer ( int port, bool cadente ) {
        var router = new Sisk.Core.Routing.Router ();
        router.MapGet ( "/echo", ( HttpRequest request ) => new HttpResponse ( EchoBody ( request ) ) );

        // 2026-12-31: bind explicitly to 127.0.0.1; the default localhost prefix can resolve to ::1 on Linux while the raw client connects to IPv4 loopback.
        var builder = HttpServer.CreateBuilder ()
            .UseListeningPort ( $"http://127.0.0.1:{port}/" )
            .UseConfiguration ( config => {
                config.ThrowExceptions = true;
                config.ErrorsLogsStream = LogStream.Empty;
                config.AccessLogsStream = LogStream.Empty;
            } )
            .UseRouter ( router );

        if (cadente) {
            builder.UseEngine ( new CadenteHttpServerEngine () );
        }

        var host = builder.Build ();
        host.Start ( verbose: false, preventHault: false );
        return host;
    }

    private static string EchoBody ( HttpRequest request ) {
        var lines = new List<string> {
            $"host={request.Headers [ "Host" ]}",
            $"x-test={request.Headers [ "X-Test" ]}",
            $"x-no-space={request.Headers [ "X-No-Space" ]}",
            $"x-leading-only={request.Headers [ "X-Leading-Only" ]}",
            $"x-trailing-only={request.Headers [ "X-Trailing-Only" ]}",
            $"x-trailing-two={request.Headers [ "X-Trailing-Two" ]}",
            $"authorization={request.Headers [ "Authorization" ]}",
            $"cookie-a={request.Cookies [ "a" ]}",
            $"cookie-b={request.Cookies [ "b" ]}"
        };
        return string.Join ( "\n", lines );
    }

    private static void AssertEchoMatches ( string response, Dictionary<string, string> expected ) {
        foreach ((string key, string value) in expected) {
            string line = $"{key}={value}";
            Assert.IsTrue (
                response.Contains ( line, StringComparison.Ordinal ),
                $"Expected response to contain '{line}'. Raw response: {response}" );
        }
    }

    private static async Task<string> SendAndReadAsync ( int port, string request ) {
        // 2026-12-31: the Default (HttpListener) engine can refuse the first connect right after Start(); retry briefly instead of failing on the startup race.
        for (int attempt = 0; ; attempt++) {
            try {
                using var client = new TcpClient ();
                using var ioCts = new CancellationTokenSource ( IoTimeout );
                await client.ConnectAsync ( IPAddress.Loopback, port, ioCts.Token );

                await using var stream = client.GetStream ();
                await stream.WriteAsync ( Encoding.ASCII.GetBytes ( request ), ioCts.Token );
                return await ReadUntilClosedAsync ( stream, ioCts.Token );
            }
            catch (SocketException) when (attempt < 20) {
                await Task.Delay ( 50 );
            }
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

    private static int GetFreePort () {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }

    private sealed class EchoHandler : HttpHostHandler {
        public override async Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            // The standalone Cadente request type exposes headers via HttpHeaderList.Get(name);
            // cookies are echoed by joining the raw Cookie lines so assertions stay engine-agnostic.
            string First ( string name ) => context.Request.Headers.Get ( name ).FirstOrDefault () ?? "";
            string cookieLines = string.Join ( ",", context.Request.Headers.Get ( "Cookie" ) );

            var lines = new List<string> {
                $"host={First ( "Host" )}",
                $"x-test={First ( "X-Test" )}",
                $"x-no-space={First ( "X-No-Space" )}",
                $"x-leading-only={First ( "X-Leading-Only" )}",
                $"x-trailing-only={First ( "X-Trailing-Only" )}",
                $"x-trailing-two={First ( "X-Trailing-Two" )}",
                $"authorization={First ( "Authorization" )}",
                $"cookie-a={CookieValue ( cookieLines, "a" )}",
                $"cookie-b={CookieValue ( cookieLines, "b" )}"
            };

            byte [] body = Encoding.ASCII.GetBytes ( string.Join ( "\n", lines ) );
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", body.Length.ToString () ) );
            await context.Response.WriteInlineContentAsync ( body, context.Client.DisconnectToken );
        }

        private static string CookieValue ( string cookieHeader, string name ) {
            foreach (string part in cookieHeader.Split ( ';' )) {
                string trimmed = part.Trim ();
                int eq = trimmed.IndexOf ( '=' );
                if (eq > 0 && string.Equals ( trimmed [ ..eq ], name, StringComparison.OrdinalIgnoreCase )) {
                    return trimmed [ (eq + 1).. ];
                }
            }

            return "";
        }
    }
}
