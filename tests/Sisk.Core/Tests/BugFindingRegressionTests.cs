// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   BugFindingRegressionTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Entity;
using Sisk.Core.Helpers;
using Sisk.Core.Http;
using Sisk.Core.Http.FileSystem;
using Sisk.Core.Http.Handlers;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

[TestClass]
public sealed class BugFindingRegressionTests {

    [TestMethod]
    [Timeout ( 20000 )]
    public async Task DefaultListenerRestartsAndStopsAfterTraffic () {
        using var host = TestHost.Start ( router => router.MapGet ( "/", ( HttpRequest request ) => new HttpResponse ( "ok" ) ) );
        using var client = TestHost.CreateClient ( host );

        for (int i = 0; i < 10; i++) {
            Assert.AreEqual ( "ok", await client.GetStringAsync ( "/" ) );
        }

        host.HttpServer.Restart ();
        Assert.AreEqual ( "ok", await client.GetStringAsync ( "/" ) );

        host.HttpServer.Stop ();
        Assert.IsFalse ( host.HttpServer.IsListening );
    }

    [TestMethod]
    public void ListeningHostDuplicatePortsDoNotCancelOut () {
        var port = new ListeningPort ( 8080 );
        var repeated = new ListeningHost ( port, port );
        var empty = new ListeningHost ();

        Assert.AreNotEqual ( repeated, empty );
        Assert.AreNotEqual ( repeated.GetHashCode (), empty.GetHashCode () );
    }

    [TestMethod]
    public void ListeningHostEqualityIgnoresPortOrder () {
        var first = new ListeningPort ( 8080 );
        var second = new ListeningPort ( 8081 );
        var forward = new ListeningHost ( first, second );
        var reverse = new ListeningHost ( second, first );

        Assert.AreEqual ( forward, reverse );
        Assert.AreEqual ( forward.GetHashCode (), reverse.GetHashCode () );
    }

    [TestMethod]
    public void ListeningHostEqualityDistinguishesPortsAndTheirCounts () {
        var first = new ListeningPort ( 8080 );
        var second = new ListeningPort ( 8081 );

        Assert.AreNotEqual ( new ListeningHost ( first ), new ListeningHost ( second ) );
        Assert.AreNotEqual ( new ListeningHost ( first, first, second ), new ListeningHost ( first, second, second ) );
    }

    [TestMethod]
    public void ListeningHostRepositoryAcceptsEmptyHostAfterDuplicatePorts () {
        var port = new ListeningPort ( 8080 );
        var repository = new ListeningHostRepository ();
        repository.Add ( new ListeningHost ( port, port ) );

        var empty = new ListeningHost ();
        Assert.IsFalse ( repository.Contains ( empty ) );
        repository.Add ( empty );
        Assert.AreEqual ( 2, repository.Count );
    }

    [TestMethod]
    public async Task MapOptionsRegisteredAfterAnotherMethodIsExecuted () {
        using var host = TestHost.Start ( r => {
            r.MapGet ( "/both", ( HttpRequest req ) => new HttpResponse ( "get" ) );
            r.MapOptions ( "/both", ( HttpRequest req ) => new HttpResponse () {
                Headers = new () { [ "X-Route-Action" ] = "options" }
            } );
        } );
        using var client = TestHost.CreateClient ( host );

        var response = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "both" ) );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "options", response.Headers.GetValues ( "X-Route-Action" ).Single () );
    }

    [TestMethod]
    public async Task SyntheticOptionsRespectsRouteUseCors () {
        using var host = TestHost.Start ( r => {
            r.Map ( new Route ( RouteMethod.Get, "/no-cors", ( HttpRequest req ) => new HttpResponse () ) { UseCors = false } );
            r.MapGet ( "/cors", ( HttpRequest req ) => new HttpResponse () );
        }, cors: new CrossOriginResourceSharingHeaders ( allowOrigin: "*", allowMethods: [ "GET" ] ) );
        using var client = TestHost.CreateClient ( host );

        var noCors = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "no-cors" ) );
        Assert.AreEqual ( HttpStatusCode.OK, noCors.StatusCode );
        Assert.IsFalse ( noCors.Headers.Contains ( "Access-Control-Allow-Origin" ) );

        var withCors = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "cors" ) );
        Assert.AreEqual ( HttpStatusCode.OK, withCors.StatusCode );
        Assert.IsTrue ( withCors.Headers.Contains ( "Access-Control-Allow-Origin" ) );
    }

    [TestMethod]
    [DataRow ( true )]
    [DataRow ( false )]
    public async Task OriginDependentCorsSendsVaryOrigin ( bool autoOrigin ) {
        var cors = autoOrigin
            ? new CrossOriginResourceSharingHeaders ( allowOrigin: CrossOriginResourceSharingHeaders.AutoAllowOrigin )
            : new CrossOriginResourceSharingHeaders ( allowOrigins: [ "https://good.example" ] );

        using var host = TestHost.Start ( r => r.MapGet ( "/api", ( HttpRequest req ) => new HttpResponse ( "ok" ) ), cors: cors );
        using var client = TestHost.CreateClient ( host );

        var request = new HttpRequestMessage ( HttpMethod.Get, "api" );
        request.Headers.Add ( "Origin", "https://good.example" );
        var response = await client.SendAsync ( request );

        Assert.AreEqual ( "https://good.example", response.Headers.GetValues ( "Access-Control-Allow-Origin" ).Single () );
        CollectionAssert.Contains ( response.Headers.Vary.ToArray (), "Origin" );
    }

    [TestMethod]
    [DataRow ( true )]
    [DataRow ( false )]
    public async Task RequestStreamRespectsMaximumContentLength ( bool sendContentLength ) {
        using var host = TestHost.Start ( r => {
            r.MapPost ( "/stream", ( HttpRequest req ) => {
                try {
                    using var ms = new MemoryStream ();
                    req.GetRequestStream ().CopyTo ( ms );
                    return new HttpResponse ( $"read={ms.Length}" );
                }
                catch (InsufficientMemoryException) {
                    return new HttpResponse ( HttpStatusCode.RequestEntityTooLarge );
                }
            } );
        }, config => config.MaximumContentLength = 1024 );
        using var client = TestHost.CreateClient ( host );

        var small = await client.PostAsync ( "stream", new DeterministicPayloadContent ( 512, sendContentLength ) );
        Assert.AreEqual ( "read=512", await small.Content.ReadAsStringAsync () );

        var large = await client.PostAsync ( "stream", new DeterministicPayloadContent ( 4096, sendContentLength ) );
        Assert.AreEqual ( HttpStatusCode.RequestEntityTooLarge, large.StatusCode );
    }

    [TestMethod]
    public async Task RequestStreamIsUnlimitedWithoutMaximumContentLength () {
        using var host = TestHost.Start ( r => {
            r.MapPost ( "/stream", ( HttpRequest req ) => {
                using var ms = new MemoryStream ();
                req.GetRequestStream ().CopyTo ( ms );
                return new HttpResponse ( $"read={ms.Length}" );
            } );
        }, config => config.MaximumContentLength = 0 );
        using var client = TestHost.CreateClient ( host );

        var response = await client.PostAsync ( "stream", new DeterministicPayloadContent ( 4096, sendContentLength: false ) );

        Assert.AreEqual ( "read=4096", await response.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    public async Task RawBodyReadsDeclaredContentLength () {
        using var host = TestHost.Start ( r => {
            r.MapPost ( "/body", ( HttpRequest req ) => new HttpResponse ( $"read={req.RawBody.Length}" ) );
        } );
        using var client = TestHost.CreateClient ( host );

        var response = await client.PostAsync ( "body", new DeterministicPayloadContent ( 200_000, sendContentLength: true ) );

        Assert.AreEqual ( "read=200000", await response.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    public async Task FileServerKeepsPlusSignInPath () {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-decode-" ).FullName;
        File.WriteAllText ( Path.Combine ( root, "a+b.txt" ), "plus" );
        File.WriteAllText ( Path.Combine ( root, "a b.txt" ), "space" );

        using var host = TestHost.Start ( r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", root ) ) );
        using var client = TestHost.CreateClient ( host );

        Assert.AreEqual ( "plus", await client.GetStringAsync ( "static/a+b.txt" ) );
        Assert.AreEqual ( "space", await client.GetStringAsync ( "static/a%20b.txt" ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerDirectoryListingEncodesSpaceAsPercent20 ( bool cadente ) {
        var root = Directory.CreateTempSubdirectory ( "sisk-file-listing-" );
        try {
            File.WriteAllText ( Path.Combine ( root.FullName, "a b.txt" ), "space" );
            File.WriteAllText ( Path.Combine ( root.FullName, "c+d.txt" ), "plus" );
            var docs = root.CreateSubdirectory ( "my docs" );
            File.WriteAllText ( Path.Combine ( docs.FullName, "café & tea.txt" ), "nested" );

            var handler = new HttpFileServerHandler ( root.FullName ) {
                AllowDirectoryListing = true,
                AllowIndex = false
            };
            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", handler ) ),
                config => {
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );
            using var client = TestHost.CreateClient ( host );

            const string spaceHref = "/static/a%20b.txt";
            const string plusHref = "/static/c%2Bd.txt";
            const string docsHref = "/static/my%20docs";
            string listing = await client.GetStringAsync ( "/static" );
            StringAssert.Contains ( listing, $"href=\"{spaceHref}\"" );
            Assert.IsFalse ( listing.Contains ( "href=\"/static/a+b.txt\"" ) );
            StringAssert.Contains ( listing, $"href=\"{plusHref}\"", StringComparison.OrdinalIgnoreCase );
            StringAssert.Contains ( listing, $"href=\"{docsHref}\"" );

            using var response = await client.GetAsync ( spaceHref );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
            Assert.AreEqual ( "space", await response.Content.ReadAsStringAsync () );
            Assert.AreEqual ( "plus", await client.GetStringAsync ( plusHref ) );

            const string nestedHref = "/static/my%20docs/caf%C3%A9%20%26%20tea.txt";
            string nested = await client.GetStringAsync ( docsHref );
            StringAssert.Contains ( nested, $"href=\"{nestedHref}\"" );
            StringAssert.Contains ( nested, "href=\"/static/\"" );
            Assert.AreEqual ( "nested", await client.GetStringAsync ( nestedHref ) );
        }
        finally {
            root.Delete ( recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerHeadOnMediaFileDoesNotWriteBody ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-head-" ).FullName;
        File.WriteAllBytes ( Path.Combine ( root, "v.mp4" ), new byte [ 300_000 ] );

        using var host = TestHost.Start (
            r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", root ) ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );

        var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );
        using var tcp = new TcpClient ();
        await tcp.ConnectAsync ( baseUri.Host, baseUri.Port, cts.Token );
        await using var stream = tcp.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"HEAD /static/v.mp4 HTTP/1.1\r\nHost: {baseUri.Authority}\r\nConnection: close\r\n\r\n" ), cts.Token );

        using var received = new MemoryStream ();
        await stream.CopyToAsync ( received, cts.Token );
        string raw = Encoding.Latin1.GetString ( received.ToArray () );

        int headEnd = raw.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        Assert.IsTrue ( headEnd > 0, raw );

        string headHeaders = raw [ ..headEnd ];
        StringAssert.StartsWith ( headHeaders, "HTTP/1.1 200" );
        StringAssert.Contains ( headHeaders.ToLowerInvariant (), "content-length: 300000" );
        Assert.AreEqual ( headEnd + 4, raw.Length );
    }

    [TestMethod]
    [DataRow ( 204, false, false )]
    [DataRow ( 204, true, false )]
    [DataRow ( 204, true, true )]
    [DataRow ( 304, false, false )]
    [DataRow ( 304, true, false )]
    [DataRow ( 304, true, true )]
    public async Task Status204And304DoNotWriteBodyOnTheWire ( int status, bool cadente, bool chunked ) {
        using var host = TestHost.Start (
            router => {
                router.MapGet ( "/status", ( HttpRequest req ) => new HttpResponse ( status, new StringContent ( "LEAKED-BODY" ) ) {
                    SendChunked = chunked
                } );
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );

        var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );
        using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );
        using var tcp = new TcpClient ();
        await tcp.ConnectAsync ( baseUri.Host, baseUri.Port, cts.Token );
        await using var stream = tcp.GetStream ();
        using var reader = new StreamReader ( stream, Encoding.Latin1 );

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /status HTTP/1.1\r\nHost: {baseUri.Authority}\r\n\r\n" ), cts.Token );
        StringAssert.StartsWith ( await reader.ReadLineAsync ( cts.Token ), $"HTTP/1.1 {status} " );

        while (true) {
            string? header = await reader.ReadLineAsync ( cts.Token );
            Assert.IsNotNull ( header, "Connection closed before the end of the response headers." );
            if (header.Length == 0)
                break;

            // 2026-12-28: HttpListener can add Content-Length: 0 when closing an empty response.
            if (cadente) {
                Assert.IsFalse ( header.StartsWith ( "Content-Length:", StringComparison.OrdinalIgnoreCase ), header );
                Assert.IsFalse ( header.StartsWith ( "Transfer-Encoding:", StringComparison.OrdinalIgnoreCase ), header );
            }
        }

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET /ok HTTP/1.1\r\nHost: {baseUri.Authority}\r\nConnection: close\r\n\r\n" ), cts.Token );
        string nextResponse = await reader.ReadToEndAsync ( cts.Token );
        Assert.IsTrue ( nextResponse.StartsWith ( "HTTP/1.1 200 ", StringComparison.Ordinal ), nextResponse );
        StringAssert.EndsWith ( nextResponse, "\r\n\r\nok" );
    }

    [TestMethod]
    public void FileServerRootContainmentRejectsSiblingWithSamePrefix () {
        string baseDirectory = Directory.CreateTempSubdirectory ( "sisk-file-root-boundary-" ).FullName;

        try {
            string root = Path.Combine ( baseDirectory, "public" );
            string sibling = Path.Combine ( baseDirectory, "public-secret" );
            Directory.CreateDirectory ( root );
            Directory.CreateDirectory ( sibling );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );
            File.WriteAllText ( Path.Combine ( sibling, "secret.txt" ), "SECRET" );

            var handler = new RootBoundaryExposedHandler ( root );

            Assert.IsTrue ( handler.Contained ( root ) );
            Assert.IsFalse ( handler.ReparseBetween ( root ) );
            Assert.IsTrue ( handler.Contained ( Path.Combine ( root, "ok.txt" ) ) );
            Assert.IsFalse ( handler.ReparseBetween ( Path.Combine ( root, "ok.txt" ) ) );

            Assert.IsFalse ( handler.Contained ( sibling ) );
            Assert.IsTrue ( handler.ReparseBetween ( sibling ) );
            Assert.IsFalse ( handler.Contained ( Path.Combine ( sibling, "secret.txt" ) ) );
            Assert.IsTrue ( handler.ReparseBetween ( Path.Combine ( sibling, "secret.txt" ) ) );
            Assert.IsFalse ( handler.Contained ( Path.Combine ( root, "..", "public-secret", "secret.txt" ) ) );
            Assert.IsTrue ( handler.ReparseBetween ( Path.Combine ( root, "..", "public-secret", "secret.txt" ) ) );

            Assert.IsFalse ( handler.Contained ( baseDirectory ) );
            Assert.IsTrue ( handler.ReparseBetween ( baseDirectory ) );
        }
        finally {
            Directory.Delete ( baseDirectory, recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerCustomResolvePathRejectsSiblingRootEscape ( bool cadente ) {
        string baseDirectory = Directory.CreateTempSubdirectory ( "sisk-file-root-boundary-http-" ).FullName;

        try {
            string root = Path.Combine ( baseDirectory, "public" );
            string sibling = Path.Combine ( baseDirectory, "public-secret" );
            Directory.CreateDirectory ( root );
            Directory.CreateDirectory ( sibling );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );
            File.WriteAllText ( Path.Combine ( sibling, "secret.txt" ), "SECRET" );

            var customHandler = new CustomResolvePathHandler ( root ) {
                AllowDirectoryListing = false,
                AllowIndex = false
            };

            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/custom", customHandler ) ),
                config => {
                    config.ErrorsLogsStream = null;
                    config.AccessLogsStream = null;
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );

            var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

            string okResponse = await SendRawGetAsync ( baseUri, "/custom/ok.txt" );
            int okHeadEnd = okResponse.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
            Assert.IsTrue ( okHeadEnd > 0, okResponse );
            StringAssert.StartsWith ( okResponse, "HTTP/1.1 200" );
            Assert.AreEqual ( "OK", okResponse [ ( okHeadEnd + 4 ) .. ].TrimEnd ( '\r', '\n' ) );

            string escapeResponse = await SendRawGetAsync ( baseUri, "/custom/..%2fpublic-secret%2fsecret.txt" );
            StringAssert.StartsWith ( escapeResponse, "HTTP/1.1 404" );
            Assert.IsFalse ( escapeResponse.Contains ( "SECRET", StringComparison.Ordinal ), escapeResponse );
        }
        finally {
            Directory.Delete ( baseDirectory, recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerIsRequestAllowedBlocksPrivateSegmentWhenPathIsEncoded ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-allow-path-private-" ).FullName;

        try {
            Directory.CreateDirectory ( Path.Combine ( root, "private" ) );
            File.WriteAllText ( Path.Combine ( root, "private", "secret.txt" ), "PRIVATE-SECRET" );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );

            var handler = new PrivateSegmentBlockHandler ( root );

            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", handler ) ),
                config => {
                    config.ErrorsLogsStream = null;
                    config.AccessLogsStream = null;
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );

            var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

            StringAssert.StartsWith ( await SendRawGetAsync ( baseUri, "/static/ok.txt" ), "HTTP/1.1 200" );

            foreach (string target in new [] {
                "/static/private/secret.txt",
                "/static/private%2Fsecret.txt",
                "/static/private%2fsecret.txt",
                "/static/private%5Csecret.txt"
            }) {
                string response = await SendRawGetAsync ( baseUri, target );
                StringAssert.StartsWith ( response, "HTTP/1.1 403" );
                Assert.IsFalse ( response.Contains ( "PRIVATE-SECRET", StringComparison.Ordinal ), response );
            }
        }
        finally {
            Directory.Delete ( root, recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerIsRequestAllowedBlocksEnvFileWhenPathIsEncoded ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-allow-path-env-" ).FullName;

        try {
            File.WriteAllText ( Path.Combine ( root, "secret.env" ), "ENV-SECRET" );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );

            var handler = new EnvFileBlockHandler ( root );

            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", handler ) ),
                config => {
                    config.ErrorsLogsStream = null;
                    config.AccessLogsStream = null;
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );

            var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

            StringAssert.StartsWith ( await SendRawGetAsync ( baseUri, "/static/ok.txt" ), "HTTP/1.1 200" );

            foreach (string target in new [] {
                "/static/secret.env",
                "/static/secret.env%20"
            }) {
                string response = await SendRawGetAsync ( baseUri, target );
                StringAssert.StartsWith ( response, "HTTP/1.1 403" );
                Assert.IsFalse ( response.Contains ( "ENV-SECRET", StringComparison.Ordinal ), response );
            }
        }
        finally {
            Directory.Delete ( root, recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerIsRequestAllowedBlocksSpaceAndPlusPathsWhenEncoded ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-allow-path-space-plus-" ).FullName;

        try {
            Directory.CreateDirectory ( Path.Combine ( root, "private files" ) );
            Directory.CreateDirectory ( Path.Combine ( root, "plus+dir" ) );
            File.WriteAllText ( Path.Combine ( root, "private files", "secret.txt" ), "SPACE-SECRET" );
            File.WriteAllText ( Path.Combine ( root, "plus+dir", "secret.txt" ), "PLUS-SECRET" );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );

            var handler = new SpaceAndPlusBlockHandler ( root );

            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", handler ) ),
                config => {
                    config.ErrorsLogsStream = null;
                    config.AccessLogsStream = null;
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );

            var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

            StringAssert.StartsWith ( await SendRawGetAsync ( baseUri, "/static/ok.txt" ), "HTTP/1.1 200" );

            foreach (string target in new [] {
                "/static/private%20files/secret.txt",
                "/static/plus+dir/secret.txt",
                "/static/plus%2Bdir/secret.txt"
            }) {
                string response = await SendRawGetAsync ( baseUri, target );
                StringAssert.StartsWith ( response, "HTTP/1.1 403" );
                Assert.IsFalse ( response.Contains ( "SPACE-SECRET", StringComparison.Ordinal ), response );
                Assert.IsFalse ( response.Contains ( "PLUS-SECRET", StringComparison.Ordinal ), response );
            }
        }
        finally {
            Directory.Delete ( root, recursive: true );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerLegacyIsRequestAllowedHookStillBlocksRequestPath ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-allow-path-legacy-" ).FullName;

        try {
            Directory.CreateDirectory ( Path.Combine ( root, "private" ) );
            File.WriteAllText ( Path.Combine ( root, "private", "secret.txt" ), "PRIVATE-SECRET" );
            File.WriteAllText ( Path.Combine ( root, "ok.txt" ), "OK" );

            var handler = new LegacyPrivateSegmentBlockHandler ( root );

            using var host = TestHost.Start (
                r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", handler ) ),
                config => {
                    config.ErrorsLogsStream = null;
                    config.AccessLogsStream = null;
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );

            var baseUri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

            StringAssert.StartsWith ( await SendRawGetAsync ( baseUri, "/static/ok.txt" ), "HTTP/1.1 200" );

            string response = await SendRawGetAsync ( baseUri, "/static/private/secret.txt" );
            StringAssert.StartsWith ( response, "HTTP/1.1 403" );
            Assert.IsFalse ( response.Contains ( "PRIVATE-SECRET", StringComparison.Ordinal ), response );
        }
        finally {
            Directory.Delete ( root, recursive: true );
        }
    }

    private static async Task<string> SendRawGetAsync ( Uri baseUri, string target ) {
        using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );
        using var tcp = new TcpClient ();
        await tcp.ConnectAsync ( baseUri.Host, baseUri.Port, cts.Token );
        await using var stream = tcp.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET {target} HTTP/1.1\r\nHost: {baseUri.Authority}\r\nConnection: close\r\n\r\n" ), cts.Token );

        using var received = new MemoryStream ();
        await stream.CopyToAsync ( received, cts.Token );
        return Encoding.Latin1.GetString ( received.ToArray () );
    }

    private sealed class RootBoundaryExposedHandler : HttpFileServerHandler {
        public RootBoundaryExposedHandler ( string root ) : base ( root ) { }

        public bool Contained ( string path ) => IsPathContainedInRoot ( path );

        public bool ReparseBetween ( string path ) => ContainsReparsePointBetweenRootAndPath ( path );
    }

    private sealed class CustomResolvePathHandler : HttpFileServerHandler {
        public CustomResolvePathHandler ( string root ) : base ( root ) { }

        protected override FileSystemInfo? ResolvePath ( string path ) {
            string [] prefixParts = PathHelper.Split ( RoutePrefix );
            string [] pathParts = PathHelper.Split ( path );
            string relative = string.Join ( '/', pathParts.Skip ( prefixParts.Length ) );
            string fullPath = Path.GetFullPath ( Path.Combine ( RootDirectoryPath, relative ) );

            if (!IsPathContainedInRoot ( fullPath ) || ContainsReparsePointBetweenRootAndPath ( fullPath )) {
                return null;
            }

            if (Directory.Exists ( fullPath )) {
                return new DirectoryInfo ( fullPath );
            }
            else if (File.Exists ( fullPath )) {
                return new FileInfo ( fullPath );
            }

            return null;
        }
    }

    private sealed class PrivateSegmentBlockHandler : HttpFileServerHandler {
        public PrivateSegmentBlockHandler ( string root ) : base ( root ) { }

        protected override bool IsRequestAllowed ( HttpRequest request, string requestPath ) {
            string normalizedPath = requestPath.Replace ( '\\', '/' );
            return !normalizedPath.Contains ( "/private/" );
        }
    }

    private sealed class EnvFileBlockHandler : HttpFileServerHandler {
        public EnvFileBlockHandler ( string root ) : base ( root ) { }

        protected override bool IsRequestAllowed ( HttpRequest request, string requestPath ) {
            // Windows trims trailing spaces and dots when opening a file (2026-12-26).
            string normalizedPath = requestPath.TrimEnd ( ' ', '.' );
            return !normalizedPath.EndsWith ( ".env", StringComparison.OrdinalIgnoreCase );
        }
    }

    private sealed class SpaceAndPlusBlockHandler : HttpFileServerHandler {
        public SpaceAndPlusBlockHandler ( string root ) : base ( root ) { }

        protected override bool IsRequestAllowed ( HttpRequest request, string requestPath ) {
            string normalizedPath = requestPath.Replace ( '\\', '/' );
            return !normalizedPath.Contains ( "/private files/" )
                   && !normalizedPath.Contains ( "/plus+dir/" );
        }
    }

    private sealed class LegacyPrivateSegmentBlockHandler : HttpFileServerHandler {
        public LegacyPrivateSegmentBlockHandler ( string root ) : base ( root ) { }

        protected override bool IsRequestAllowed ( HttpRequest request ) =>
            !request.Path.Contains ( "/private/" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerNonAsciiAttachmentUsesRfc5987FileNameStar ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-cd-" ).FullName;
        File.WriteAllText ( Path.Combine ( root, "ação.qqq" ), "non-ascii" );
        File.WriteAllText ( Path.Combine ( root, "normal.qqq" ), "ascii" );

        using var host = TestHost.Start (
            r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", root ) ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        var nonAscii = await client.GetAsync ( "static/" + Uri.EscapeDataString ( "ação.qqq" ) );
        Assert.AreEqual ( HttpStatusCode.OK, nonAscii.StatusCode );
        string nonAsciiDisposition = nonAscii.Content.Headers.GetValues ( "Content-Disposition" ).Single ();
        StringAssert.Contains ( nonAsciiDisposition, "filename*=utf-8''a%C3%A7%C3%A3o.qqq" );
        Assert.IsFalse ( nonAsciiDisposition.Contains ( "=?utf-8?B?", StringComparison.Ordinal ), nonAsciiDisposition );
        Assert.AreEqual ( "non-ascii", await nonAscii.Content.ReadAsStringAsync () );

        var ascii = await client.GetAsync ( "static/normal.qqq" );
        Assert.AreEqual ( HttpStatusCode.OK, ascii.StatusCode );
        string asciiDisposition = ascii.Content.Headers.GetValues ( "Content-Disposition" ).Single ();
        StringAssert.Contains ( asciiDisposition, "filename=normal.qqq" );
        Assert.IsFalse ( asciiDisposition.Contains ( "filename*=", StringComparison.Ordinal ), asciiDisposition );
        Assert.AreEqual ( "ascii", await ascii.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FileServerUppercaseExtensionsResolveMimeTypeCaseInsensitively ( bool cadente ) {
        string root = Directory.CreateTempSubdirectory ( "sisk-file-mime-" ).FullName;
        File.WriteAllText ( Path.Combine ( root, "README.TXT" ), "uppercase text" );
        File.WriteAllBytes ( Path.Combine ( root, "PHOTO.JPG" ), new byte [] { 0xFF, 0xD8, 0xFF, 0xD9 } );
        File.WriteAllBytes ( Path.Combine ( root, "VIDEO.MP4" ), new byte [ 1024 ] );

        using var host = TestHost.Start (
            r => r.Map ( HttpFileServer.CreateServingRoute ( "/static", root ) ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        var text = await client.GetAsync ( "static/README.TXT" );
        Assert.AreEqual ( HttpStatusCode.OK, text.StatusCode );
        Assert.AreEqual ( "text/plain", text.Content.Headers.ContentType?.MediaType );
        Assert.AreEqual ( "utf-8", text.Content.Headers.ContentType?.CharSet );
        Assert.AreEqual ( "inline", text.Content.Headers.ContentDisposition?.DispositionType );
        Assert.AreEqual ( "uppercase text", await text.Content.ReadAsStringAsync () );

        var image = await client.GetAsync ( "static/PHOTO.JPG" );
        Assert.AreEqual ( HttpStatusCode.OK, image.StatusCode );
        Assert.AreEqual ( "image/jpeg", image.Content.Headers.ContentType?.MediaType );
        Assert.AreEqual ( "inline", image.Content.Headers.ContentDisposition?.DispositionType );

        var video = await client.GetAsync ( "static/VIDEO.MP4" );
        Assert.AreEqual ( HttpStatusCode.OK, video.StatusCode );
        Assert.AreEqual ( "video/mp4", video.Content.Headers.ContentType?.MediaType );
    }

    [TestMethod]
    public void MimeHelperResolvesExtensionsCaseInsensitively () {
        Assert.AreEqual ( "text/plain", MimeHelper.GetMimeType ( ".TXT" ) );
        Assert.AreEqual ( "text/plain", MimeHelper.GetMimeType ( "TXT" ) );
        Assert.AreEqual ( "image/jpeg", MimeHelper.GetMimeType ( "dir/photo.JPG" ) );
        Assert.AreEqual ( "video/mp4", MimeHelper.GetMimeType ( "dir/VIDEO.MP4" ) );
        Assert.AreEqual ( "application/octet-stream", MimeHelper.GetMimeType ( ".UNKNOWN" ) );
    }

    [TestMethod]
    [DataRow ( false, true )]
    [DataRow ( false, false )]
    [DataRow ( true, true )]
    [DataRow ( true, false )]
    public async Task ThrowingForwardingResolverReturns500AndKeepsServing ( bool cadente, bool asyncProcessing ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "ok" ) ),
            config => {
                config.ForwardingResolver = new ThrowingForwardingResolver ();
                config.AsyncRequestProcessing = asyncProcessing;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var bad = new HttpRequestMessage ( HttpMethod.Get, "" );
        bad.Headers.Add ( "X-Throw", "1" );
        var badResponse = await client.SendAsync ( bad );
        Assert.AreEqual ( HttpStatusCode.InternalServerError, badResponse.StatusCode );

        Assert.AreEqual ( "ok", await client.GetStringAsync ( "" ) );
    }

    [TestMethod]
    [DataRow ( false, "null" )]
    [DataRow ( false, "empty" )]
    [DataRow ( true, "null" )]
    [DataRow ( true, "empty" )]
    public async Task NullOrEmptyForwardingResolverHostSingleHostReturns200WithEmptyHost ( bool cadente, string mode ) {
        var closeHandler = new CollectingRequestCloseHandler ();
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( req.Host is null ? "host=<null>" : $"host=[{req.Host}]" ) ),
            config => {
                config.ForwardingResolver = new ConditionalForwardingResolver ();
                config.ThrowExceptions = false;
                config.AccessLogsStream = null;
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        host.HttpServer.RegisterHandler ( closeHandler );
        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );

        using var badRequest = new HttpRequestMessage ( HttpMethod.Get, "" );
        badRequest.Headers.Add ( "X-Host-Mode", mode );
        using var badResponse = await client.SendAsync ( badRequest );
        Assert.AreEqual ( HttpStatusCode.OK, badResponse.StatusCode );
        Assert.AreEqual ( "host=[]", await badResponse.Content.ReadAsStringAsync () );

        using var okResponse = await client.GetAsync ( "" );
        Assert.AreEqual ( HttpStatusCode.OK, okResponse.StatusCode );
        string okBody = await okResponse.Content.ReadAsStringAsync ();
        Assert.IsTrue ( okBody.StartsWith ( "host=[", StringComparison.Ordinal ) && okBody.EndsWith ( "]", StringComparison.Ordinal ) && okBody.Length > "host=[]".Length, okBody );

        var results = await WaitForResultsAsync ( closeHandler, 2 );
        Assert.AreEqual ( 2, results.Count );
        foreach (var result in results) {
            Assert.IsNull ( result.ServerException );
            Assert.AreEqual ( HttpServerExecutionStatus.Executed, result.Status );
        }
    }

    [TestMethod]
    [DataRow ( false, "null" )]
    [DataRow ( false, "empty" )]
    [DataRow ( true, "null" )]
    [DataRow ( true, "empty" )]
    public async Task NullOrEmptyForwardingResolverHostMultipleHostsReturns400WithoutException ( bool cadente, string mode ) {
        ushort portA = ListeningPort.GetRandomPort ().Port;
        ushort portB = ListeningPort.GetRandomPort ().Port;
        while (portB == portA)
            portB = ListeningPort.GetRandomPort ().Port;

        var routerA = new Router ();
        routerA.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "a" ) );
        var routerB = new Router ();
        routerB.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "b" ) );

        var config = new HttpServerConfiguration () {
            AccessLogsStream = null,
            ErrorsLogsStream = null,
            ThrowExceptions = false,
            ForwardingResolver = new ConditionalForwardingResolver ()
        };
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "localhost", portA ) ) { Router = routerA } );
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "localhost", portB ) ) { Router = routerB } );
        if (cadente)
            config.Engine = new CadenteHttpServerEngine ();

        using var server = new HttpServer ( config );
        var closeHandler = new CollectingRequestCloseHandler ();
        server.RegisterHandler ( closeHandler );
        server.Start ();

        using var client = new HttpClient ( new HttpClientHandler { AllowAutoRedirect = false } ) {
            BaseAddress = new Uri ( $"http://localhost:{portA}/" ),
            Timeout = TimeSpan.FromSeconds ( 10 )
        };

        using var badRequest = new HttpRequestMessage ( HttpMethod.Get, "" );
        badRequest.Headers.Add ( "X-Host-Mode", mode );
        using var badResponse = await client.SendAsync ( badRequest );
        Assert.AreEqual ( HttpStatusCode.BadRequest, badResponse.StatusCode );

        using var okResponse = await client.GetAsync ( "" );
        Assert.AreEqual ( HttpStatusCode.OK, okResponse.StatusCode );
        Assert.AreEqual ( "a", await okResponse.Content.ReadAsStringAsync () );

        var results = await WaitForResultsAsync ( closeHandler, 2 );
        Assert.AreEqual ( 2, results.Count );
        Assert.IsNull ( results [ 0 ].ServerException );
        Assert.AreEqual ( HttpServerExecutionStatus.DnsUnknownHost, results [ 0 ].Status );
        Assert.IsNull ( results [ 1 ].ServerException );
        Assert.AreEqual ( HttpServerExecutionStatus.Executed, results [ 1 ].Status );
    }

    [TestMethod]
    public void EmptySubjectDoesNotMatchWildcardDnsPattern () {
        Assert.IsTrue ( InvokeIsDnsMatch ( "*", "localhost" ) );
        Assert.IsFalse ( InvokeIsDnsMatch ( "*", "" ) );
        Assert.IsFalse ( InvokeIsDnsMatch ( "*", null ) );
        Assert.IsFalse ( InvokeIsDnsMatch ( "*", "   " ) );
        Assert.IsFalse ( InvokeIsDnsMatch ( "localhost", "" ) );
        Assert.IsFalse ( InvokeIsDnsMatch ( "localhost", null ) );
        Assert.IsTrue ( InvokeIsDnsMatch ( "localhost", "localhost" ) );
    }

    private static bool InvokeIsDnsMatch ( string wildcardPattern, string? subject ) {
        Type internalsType = typeof ( HttpServer ).Assembly.GetTypes ().Single ( t => t.Name == "HttpStringInternals" );
        MethodInfo? method = internalsType.GetMethod ( "IsDnsMatch", BindingFlags.Public | BindingFlags.Static );
        Assert.IsNotNull ( method );
        object? result = method!.Invoke ( null, [ wildcardPattern, subject ] );
        Assert.IsInstanceOfType<bool> ( result );
        return (bool) result!;
    }

    private static async Task<IReadOnlyList<HttpServerExecutionResult>> WaitForResultsAsync ( CollectingRequestCloseHandler handler, int expectedCount ) {
        long deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline) {
            var snapshot = handler.Snapshot ();
            if (snapshot.Count >= expectedCount)
                return snapshot;

            await Task.Delay ( 25 );
        }

        Assert.Fail ( $"Expected {expectedCount} execution result(s), but received {handler.Snapshot ().Count}." );
        return handler.Snapshot ();
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task NullForwardingResolverFallsBackToConnectingAddress ( bool cadente ) {
        var resolver = new NullClientAddressResolver ();
        using var logWriter = new StringWriter ();
        using var accessLog = new LogStream ( logWriter );
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => {
                string first = req.RemoteAddress?.ToString () ?? "<null>";
                string second = req.RemoteAddress?.ToString () ?? "<null>";
                string third = req.RemoteAddress?.ToString () ?? "<null>";
                string rawLine = req.GetRawHttpRequest ( appendExtraInfo: true )
                    .Split ( '\n' )
                    .Select ( line => line.Trim () )
                    .FirstOrDefault ( line => line.Contains ( ":remote-ip:" ) ) ?? "<missing>";
                return new HttpResponse ( string.Join ( "\n", first, second, third, rawLine ) );
            } ),
            config => {
                config.ForwardingResolver = resolver;
                config.AccessLogsStream = accessLog;
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        string body = await client.GetStringAsync ( "" );
        string [] lines = body.Split ( '\n' ).Select ( line => line.Trim () ).ToArray ();
        Assert.AreEqual ( 4, lines.Length, body );

        string? connectingAddress = resolver.LastConnectingAddress?.ToString ();
        Assert.IsNotNull ( connectingAddress );
        Assert.AreNotEqual ( "<null>", lines [ 0 ], body );
        Assert.AreEqual ( connectingAddress, lines [ 0 ] );
        Assert.AreEqual ( connectingAddress, lines [ 1 ] );
        Assert.AreEqual ( connectingAddress, lines [ 2 ] );
        Assert.IsTrue ( IPAddress.IsLoopback ( IPAddress.Parse ( lines [ 0 ] ) ), body );
        StringAssert.Contains ( lines [ 3 ], $":remote-ip: {connectingAddress} " );
        Assert.AreEqual ( 1, resolver.CallCount );

        string accessLogText = await WaitForAccessLogTextAsync ( accessLog, logWriter, connectingAddress! );
        StringAssert.Contains ( accessLogText, $"{connectingAddress} - [" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task FixedForwardingResolverAddressIsNotOverwrittenByFallback ( bool cadente ) {
        var forwardedAddress = IPAddress.Parse ( "203.0.113.9" );
        var resolver = new FixedClientAddressResolver ( forwardedAddress );
        using var logWriter = new StringWriter ();
        using var accessLog = new LogStream ( logWriter );
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => {
                string first = req.RemoteAddress?.ToString () ?? "<null>";
                string second = req.RemoteAddress?.ToString () ?? "<null>";
                return new HttpResponse ( $"{first}\n{second}" );
            } ),
            config => {
                config.ForwardingResolver = resolver;
                config.AccessLogsStream = accessLog;
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        string body = await client.GetStringAsync ( "" );
        string [] lines = body.Split ( '\n' ).Select ( line => line.Trim () ).ToArray ();
        Assert.AreEqual ( "203.0.113.9", lines [ 0 ], body );
        Assert.AreEqual ( "203.0.113.9", lines [ 1 ], body );
        Assert.AreEqual ( 1, resolver.CallCount );

        string accessLogText = await WaitForAccessLogTextAsync ( accessLog, logWriter, "203.0.113.9" );
        StringAssert.Contains ( accessLogText, "203.0.113.9 - [" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task NullThenFixedForwardingResolverKeepsFallbackAddress ( bool cadente ) {
        var resolver = new NullThenFixedClientAddressResolver ();
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => {
                string first = req.RemoteAddress?.ToString () ?? "<null>";
                string second = req.RemoteAddress?.ToString () ?? "<null>";
                return new HttpResponse ( $"{first}\n{second}" );
            } ),
            config => {
                config.ForwardingResolver = resolver;
                config.AccessLogsStream = null;
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        string body = await client.GetStringAsync ( "" );
        string [] lines = body.Split ( '\n' ).Select ( line => line.Trim () ).ToArray ();
        Assert.AreEqual ( resolver.FirstConnectingAddress?.ToString (), lines [ 0 ], body );
        Assert.AreEqual ( lines [ 0 ], lines [ 1 ], body );
        Assert.AreEqual ( 1, resolver.CallCount );
    }

    private static async Task<string> WaitForAccessLogTextAsync ( LogStream accessLog, StringWriter logWriter, string expectedText ) {
        string text = string.Empty;
        for (int attempt = 0; attempt < 50; attempt++) {
            accessLog.Flush ();
            text = logWriter.ToString ();
            if (text.Contains ( expectedText ))
                break;
            await Task.Delay ( 100 );
        }
        return text;
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RequestHandlerExceptionHandledByCallbackKeepsServerException ( bool cadente ) {
        var closeHandler = new CapturingRequestCloseHandler ();
        using var host = TestHost.Start (
            r => {
                r.GlobalRequestHandlers = [ new ThrowingRequestHandler () ];
                r.CallbackErrorHandler = ( ex, context ) => new HttpResponse ( HttpStatusCode.InternalServerError );
                r.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "action-ok" ) );
            },
            config => {
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        host.HttpServer.RegisterHandler ( closeHandler );
        using var client = TestHost.CreateClient ( host );

        var response = await client.GetAsync ( "" );
        Assert.AreEqual ( HttpStatusCode.InternalServerError, response.StatusCode );

        var result = await closeHandler.ResultTask.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
        Assert.IsInstanceOfType<InvalidOperationException> ( result.ServerException );
        Assert.AreEqual ( "handler-boom", result.ServerException!.Message );
    }

    [TestMethod]
    [DataRow ( "x\r\nX-Injected: yes" )]
    [DataRow ( "x\nX-Injected: yes" )]
    [DataRow ( "x\rX-Injected: yes" )]
    [DataRow ( "x\0y" )]
    [DataRow ( "x\u007Fy" )]
    public void StatusDescriptionRejectsControlCharacters ( string description ) {
        Assert.ThrowsException<ProtocolViolationException> ( () => new HttpStatusInformation ( 499, description ) );
    }

    [TestMethod]
    public void StatusDescriptionAcceptsPrintableText () {
        Assert.AreEqual ( "Custom\tReason", new HttpStatusInformation ( 499, "Custom\tReason" ).Description );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task StatusDescriptionCannotInjectResponseHeaders ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( new HttpStatusInformation ( 499, "x\r\nX-Injected: yes" ) ) ),
            config => {
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        var response = await client.GetAsync ( "" );

        Assert.AreEqual ( HttpStatusCode.InternalServerError, response.StatusCode );
        Assert.IsFalse ( response.Headers.Contains ( "X-Injected" ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task OverrideHeadersReplaceCorsAndServerHeaders ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/", ( HttpRequest req ) => {
                req.Context.OverrideHeaders.AccessControlAllowOrigin = "https://override.example";
                req.Context.OverrideHeaders.Add ( "X-Powered-By", "override" );
                req.Context.OverrideHeaders.Add ( "X-Test", "from-override" );
                req.Context.ExtraHeaders.Add ( "X-Extra", "from-extra" );
                return new HttpResponse ( "ok" )
                    .WithHeader ( "X-Test", "from-response" )
                    .WithHeader ( "X-Extra", "from-response" );
            } ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            },
            cors: new CrossOriginResourceSharingHeaders ( allowOrigins: [ "https://good.example" ], allowMethods: [ "GET" ] ) );
        using var client = TestHost.CreateClient ( host );

        var request = new HttpRequestMessage ( HttpMethod.Get, "" );
        request.Headers.Add ( "Origin", "https://good.example" );
        var response = await client.SendAsync ( request );

        Assert.AreEqual ( "https://override.example", response.Headers.GetValues ( "Access-Control-Allow-Origin" ).Single () );
        Assert.AreEqual ( "override", response.Headers.GetValues ( "X-Powered-By" ).Single () );
        Assert.AreEqual ( "from-override", response.Headers.GetValues ( "X-Test" ).Single () );
        Assert.AreEqual ( "from-response,from-extra", string.Join ( ",", response.Headers.GetValues ( "X-Extra" ) ).Replace ( " ", "" ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task MultipleIPv6LiteralListeningHostsMatchTheirRouters ( bool cadente ) {
        if (!Socket.OSSupportsIPv6)
            Assert.Inconclusive ( "IPv6 is not supported on this machine." );
        if (!cadente && !OperatingSystem.IsWindows ())
            Assert.Inconclusive ( "The managed HttpListener rejects IPv6 literal prefixes outside Windows." );

        ushort portA = ListeningPort.GetRandomPort ().Port;
        ushort portB = ListeningPort.GetRandomPort ().Port;

        var routerA = new Router ();
        routerA.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "a" ) );
        var routerB = new Router ();
        routerB.MapGet ( "/", ( HttpRequest req ) => new HttpResponse ( "b" ) );

        var config = new HttpServerConfiguration () { AccessLogsStream = null, ErrorsLogsStream = null };
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "[::1]", portA ) ) { Router = routerA } );
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "[::1]", portB ) ) { Router = routerB } );
        if (cadente)
            config.Engine = new CadenteHttpServerEngine ();

        using var server = new HttpServer ( config );
        server.Start ();

        StringAssert.EndsWith ( await SendRawGetAsync ( new Uri ( $"http://[::1]:{portA}/" ) ), "\r\n\r\na" );
        StringAssert.EndsWith ( await SendRawGetAsync ( new Uri ( $"http://[::1]:{portB}/" ) ), "\r\n\r\nb" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ListeningHostPathPrefixRespectsSegmentBoundary ( bool cadente ) {
        ushort port = ListeningPort.GetRandomPort ().Port;

        var routerA = new Router ();
        routerA.MapGet ( "/app/x", ( HttpRequest req ) => new HttpResponse ( "a" ) );
        var routerB = new Router ();
        routerB.MapGet ( "/application/x", ( HttpRequest req ) => new HttpResponse ( "b" ) );

        var config = new HttpServerConfiguration () { AccessLogsStream = null, ErrorsLogsStream = null };
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "localhost", port, "/app" ) ) { Router = routerA } );
        config.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "localhost", port, "/application" ) ) { Router = routerB } );
        if (cadente)
            config.Engine = new CadenteHttpServerEngine ();

        using var server = new HttpServer ( config );
        server.Start ();

        StringAssert.EndsWith ( await SendRawGetAsync ( new Uri ( $"http://localhost:{port}/app/x" ) ), "\r\n\r\na" );
        StringAssert.EndsWith ( await SendRawGetAsync ( new Uri ( $"http://localhost:{port}/application/x" ) ), "\r\n\r\nb" );
    }

    [TestMethod]
    public void RouteMetadataDerivedClassWinsOverBaseClass () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataDerivedController () );

        Route route = GetDefinedRoute ( router, "/inherited" );

        Assert.AreEqual ( "derived", route.Bag [ "role" ] );
    }

    [TestMethod]
    public void RouteMetadataOverrideWinsOverBaseMethod () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataDerivedController () );

        Route route = GetDefinedRoute ( router, "/override" );

        Assert.AreEqual ( "derived-method", route.Bag [ "role" ] );
    }

    [TestMethod]
    public void RouteMetadataMostDerivedWinsInThreeLevelHierarchy () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataGrandChildController () );

        Route route = GetDefinedRoute ( router, "/three-level" );

        Assert.AreEqual ( "child", route.Bag [ "level" ] );
    }

    [TestMethod]
    public void RouteMetadataMethodWinsOverClass () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataDerivedWithMethodMetadataController () );

        Route route = GetDefinedRoute ( router, "/method-meta" );

        Assert.AreEqual ( "method-level", route.Bag [ "role" ] );
    }

    [TestMethod]
    public void RouteMetadataDerivedWithoutOwnMetadataInheritsBase () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataDerivedNoOwnMetadataController () );

        Route route = GetDefinedRoute ( router, "/inherited" );

        Assert.AreEqual ( "base", route.Bag [ "role" ] );
        Assert.AreEqual ( "base-method", route.Bag [ "owner" ] );
    }

    [TestMethod]
    public void RouteMetadataDistinctKeysFromBaseAndDerivedCoexist () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataDerivedController () );

        Route route = GetDefinedRoute ( router, "/inherited" );

        Assert.AreEqual ( "b", route.Bag [ "base-only" ] );
        Assert.AreEqual ( "d", route.Bag [ "derived-only" ] );
    }

    [TestMethod]
    public void RouteMetadataDerivedWinsWithDifferentKeyCasing () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataCasingDerivedController () );

        Route route = GetDefinedRoute ( router, "/casing" );

        Assert.AreEqual ( "derived-lower", route.Bag [ "role" ] );
        Assert.AreEqual ( "derived-lower", route.Bag [ "ROLE" ] );
    }

    [TestMethod]
    public void RouterModulePrefixPropertyOverridesRoutePrefixAttribute () {
        var router = new Router ();
        router.MapInstance ( new AttrAndPropertyPrefixModule () { Prefix = "/prop" } );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/prop/attr-prop", route.Path );
    }

    [TestMethod]
    public void RouterModulePrefixHasPrefixOverridesRoutePrefixAttribute () {
        var router = new Router ();
        router.MapInstance ( new HasPrefixModule () );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/hasprop/attr-hasprop", route.Path );
    }

    [TestMethod]
    public void RouterModulePrefixAttributeOnlyModuleUsesAttributePrefix () {
        var router = new Router ();
        router.MapInstance ( new AttributeOnlyPrefixModule () );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/attr/only-attr", route.Path );
    }

    [TestMethod]
    public void RouterModulePrefixPropertyOnlyModuleUsesPropertyPrefix () {
        var router = new Router ();
        router.MapInstance ( new PropertyOnlyPrefixModule () { Prefix = "/prop" } );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/prop/only-prop", route.Path );
    }

    [TestMethod]
    public void RouterModulePrefixOverridesRoutePrefixAttributeWithRouterPrefix () {
        var router = new Router () { Prefix = "/api" };
        router.MapInstance ( new AttrAndPropertyPrefixModule () { Prefix = "/prop" } );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/api/prop/attr-prop", route.Path );
    }

    [TestMethod]
    public void RouterModulePrefixDerivedOverridesBaseRoutePrefixAttribute () {
        var router = new Router ();
        router.MapInstance ( new DerivedPrefixModule () { Prefix = "/derived" } );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "/derived/base-route", route.Path );
    }

    [TestMethod]
    public void RegexRouteUnnamedGroupDoesNotLeakNumericParameter () {
        var router = new Router ();
        var route = new RegexRoute ( RouteMethod.Get, @"^/files/([a-z]+)$", req => new HttpResponse () );

        RouteMatch match = route.Match ( "/files/abc", router );

        Assert.IsTrue ( match.Success );
        Assert.IsNotNull ( match.Parameters );
        Assert.AreEqual ( 0, match.Parameters.Count );
        AssertNoNumericParameterKeys ( match.Parameters );
    }

    [TestMethod]
    public void RegexRouteMixedUnnamedAndNamedGroupsOnlyExposeNamed () {
        var router = new Router ();
        var route = new RegexRoute ( RouteMethod.Get, @"^/pair/([a-z]+)/(?<name>[a-z]+)$", req => new HttpResponse () );

        RouteMatch match = route.Match ( "/pair/foo/bar", router );

        Assert.IsTrue ( match.Success );
        Assert.IsNotNull ( match.Parameters );
        Assert.AreEqual ( 1, match.Parameters.Count );
        Assert.AreEqual ( "bar", match.Parameters [ "name" ] );
        Assert.IsNull ( match.Parameters [ "1" ] );
        AssertNoNumericParameterKeys ( match.Parameters );
    }

    [TestMethod]
    public void RegexRouteUnanchoredMatchDoesNotLeakGroupZero () {
        var router = new Router ();
        var route = new RegexRoute ( RouteMethod.Get, "/admin", req => new HttpResponse () );

        RouteMatch match = route.Match ( "/x/admin/y", router );

        Assert.IsTrue ( match.Success );
        Assert.IsNotNull ( match.Parameters );
        Assert.AreEqual ( 0, match.Parameters.Count );
        Assert.IsNull ( match.Parameters [ "0" ] );
        AssertNoNumericParameterKeys ( match.Parameters );
    }

    [TestMethod]
    public void RegexRouteNamedGroupsAreExposedAsParameters () {
        var router = new Router ();

        var idRoute = new RegexRoute ( RouteMethod.Get, @"^/users/(?<id>\d+)$", req => new HttpResponse () );
        RouteMatch idMatch = idRoute.Match ( "/users/42", router );

        Assert.IsTrue ( idMatch.Success );
        Assert.IsNotNull ( idMatch.Parameters );
        Assert.AreEqual ( "42", idMatch.Parameters [ "id" ] );
        AssertNoNumericParameterKeys ( idMatch.Parameters );

        var namedRoute = new RegexRoute ( RouteMethod.Get, @"^/x/(?<a>[a-z]+)/y/(?<b>[a-z]+)$", req => new HttpResponse () );
        RouteMatch namedMatch = namedRoute.Match ( "/x/foo/y/bar", router );

        Assert.IsTrue ( namedMatch.Success );
        Assert.IsNotNull ( namedMatch.Parameters );
        Assert.AreEqual ( "foo", namedMatch.Parameters [ "a" ] );
        Assert.AreEqual ( "bar", namedMatch.Parameters [ "b" ] );
        AssertNoNumericParameterKeys ( namedMatch.Parameters );
    }

    [TestMethod]
    public void RegexRouteUnnamedGroupAtCoincidentalIndexDoesNotLeak () {
        var router = new Router ();
        var route = new RegexRoute ( RouteMethod.Get, @"^/([a-z]+)$", req => new HttpResponse () );

        RouteMatch match = route.Match ( "/abc", router );

        Assert.IsTrue ( match.Success );
        Assert.IsNotNull ( match.Parameters );
        Assert.AreEqual ( 0, match.Parameters.Count );
        AssertNoNumericParameterKeys ( match.Parameters );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RouteMetadataDerivedWinsOverHttp ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.SetObject ( new RouteMetadataDerivedController () ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        var inherited = await client.GetAsync ( "inherited" );
        Assert.AreEqual ( HttpStatusCode.OK, inherited.StatusCode );
        Assert.AreEqual ( "role=derived", await inherited.Content.ReadAsStringAsync () );

        var overridden = await client.GetAsync ( "override" );
        Assert.AreEqual ( HttpStatusCode.OK, overridden.StatusCode );
        Assert.AreEqual ( "role=derived-method", await overridden.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RegexRouteUnnamedGroupsDoNotLeakOverHttp ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.Map ( new RegexRoute ( RouteMethod.Get, @"^/files/([a-z]+)$", req => new HttpResponse ( string.Join ( ",", req.RouteParameters.Keys ) ) ) );
                r.Map ( new RegexRoute ( RouteMethod.Get, @"^/users/(?<id>\d+)$", req => new HttpResponse ( req.RouteParameters [ "id" ].GetString () ) ) );
            },
            config => {
                config.ErrorsLogsStream = null;
                config.AccessLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        string unnamedKeys = await client.GetStringAsync ( "files/abc" );
        Assert.AreEqual ( "", unnamedKeys );
        Assert.IsFalse ( unnamedKeys.Split ( ',', StringSplitOptions.RemoveEmptyEntries ).Any ( key => key.All ( char.IsDigit ) ), unnamedKeys );

        Assert.AreEqual ( "42", await client.GetStringAsync ( "users/42" ) );
    }

    [TestMethod]
    public void RouteMetadataIntermediateMethodKeySurvivesInThreeLevelOverride () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataMethodChildController () );

        Route route = GetDefinedRoute ( router, "/method-three-level" );

        Assert.AreEqual ( "p", route.Bag [ "parent-only" ] );
        Assert.AreEqual ( "g", route.Bag [ "grand-only" ] );
        Assert.AreEqual ( "c", route.Bag [ "child-only" ] );
    }

    [TestMethod]
    public void RouteMetadataParentMethodWinsWhenChildOmitsKeyInThreeLevelOverride () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataMethodChildNoLevelController () );

        Route route = GetDefinedRoute ( router, "/method-three-level" );

        Assert.AreEqual ( "parent-method", route.Bag [ "level" ] );
        Assert.AreEqual ( "p", route.Bag [ "parent-only" ] );
    }

    [TestMethod]
    public void RouteMetadataChildMethodWinsOverParentMethodInThreeLevelOverride () {
        var router = new Router ();
        router.SetObject ( new RouteMetadataMethodChildController () );

        Route route = GetDefinedRoute ( router, "/method-three-level" );

        Assert.AreEqual ( "child-method", route.Bag [ "level" ] );
    }

    private static Route GetDefinedRoute ( Router router, string path ) =>
        router.GetDefinedRoutes ().Single ( route => route.Path == path );

    private static void AssertNoNumericParameterKeys ( NameValueCollection parameters ) {
        foreach (string? key in parameters.AllKeys) {
            Assert.IsFalse ( key is { Length: > 0 } && key.All ( char.IsDigit ), $"Unexpected numeric route parameter key '{key}'." );
        }
    }

    private static async Task<string> SendRawGetAsync ( Uri uri ) {
        using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );
        using var tcp = new TcpClient ();
        await tcp.ConnectAsync ( uri.DnsSafeHost, uri.Port, cts.Token );
        await using var stream = tcp.GetStream ();

        await stream.WriteAsync ( Encoding.ASCII.GetBytes (
            $"GET {uri.PathAndQuery} HTTP/1.1\r\nHost: {uri.Authority}\r\nConnection: close\r\n\r\n" ), cts.Token );

        using var received = new MemoryStream ();
        await stream.CopyToAsync ( received, cts.Token );
        string raw = Encoding.Latin1.GetString ( received.ToArray () );

        StringAssert.StartsWith ( raw, "HTTP/1.1 200" );
        return raw;
    }

    [RouteMetadata ( "role", "base" )]
    [RouteMetadata ( "base-only", "b" )]
    private class RouteMetadataBaseController : RouterModule {
        [RouteGet ( "/inherited" )]
        [RouteMetadata ( "owner", "base-method" )]
        public HttpResponse Inherited ( HttpRequest req ) =>
            new HttpResponse ( $"role={req.Context.MatchedRoute!.Bag [ "role" ]}" );

        [RouteGet ( "/override" )]
        [RouteMetadata ( "role", "base-method" )]
        public virtual HttpResponse Overridden ( HttpRequest req ) =>
            new HttpResponse ( $"role={req.Context.MatchedRoute!.Bag [ "role" ]}" );
    }

    [RouteMetadata ( "role", "derived" )]
    [RouteMetadata ( "derived-only", "d" )]
    private sealed class RouteMetadataDerivedController : RouteMetadataBaseController {
        [RouteMetadata ( "role", "derived-method" )]
        public override HttpResponse Overridden ( HttpRequest req ) =>
            new HttpResponse ( $"role={req.Context.MatchedRoute!.Bag [ "role" ]}" );
    }

    private sealed class RouteMetadataDerivedNoOwnMetadataController : RouteMetadataBaseController {
    }

    private sealed class RouteMetadataDerivedWithMethodMetadataController : RouteMetadataBaseController {
        [RouteGet ( "/method-meta" )]
        [RouteMetadata ( "role", "method-level" )]
        public HttpResponse MethodMeta ( HttpRequest req ) => new HttpResponse ( "method-meta" );
    }

    [RouteMetadata ( "level", "grand" )]
    private class RouteMetadataGrandBaseController : RouterModule {
        [RouteGet ( "/three-level" )]
        public HttpResponse ThreeLevel ( HttpRequest req ) => new HttpResponse ( "three-level" );
    }

    [RouteMetadata ( "level", "parent" )]
    private class RouteMetadataParentController : RouteMetadataGrandBaseController {
    }

    [RouteMetadata ( "level", "child" )]
    private sealed class RouteMetadataGrandChildController : RouteMetadataParentController {
    }

    [RouteMetadata ( "ROLE", "base-upper" )]
    private class RouteMetadataCasingBaseController : RouterModule {
        [RouteGet ( "/casing" )]
        public HttpResponse Casing ( HttpRequest req ) => new HttpResponse ( "casing" );
    }

    [RouteMetadata ( "role", "derived-lower" )]
    private sealed class RouteMetadataCasingDerivedController : RouteMetadataCasingBaseController {
    }

    private class RouteMetadataMethodGrandBaseController : RouterModule {
        [RouteGet ( "/method-three-level" )]
        [RouteMetadata ( "level", "grand-method" )]
        [RouteMetadata ( "grand-only", "g" )]
        public virtual HttpResponse MethodThreeLevel ( HttpRequest req ) => new HttpResponse ( "grand" );
    }

    private class RouteMetadataMethodParentController : RouteMetadataMethodGrandBaseController {
        [RouteMetadata ( "level", "parent-method" )]
        [RouteMetadata ( "parent-only", "p" )]
        public override HttpResponse MethodThreeLevel ( HttpRequest req ) => new HttpResponse ( "parent" );
    }

    private sealed class RouteMetadataMethodChildController : RouteMetadataMethodParentController {
        [RouteMetadata ( "level", "child-method" )]
        [RouteMetadata ( "child-only", "c" )]
        public override HttpResponse MethodThreeLevel ( HttpRequest req ) => new HttpResponse ( "child" );
    }

    private sealed class RouteMetadataMethodChildNoLevelController : RouteMetadataMethodParentController {
        [RouteMetadata ( "child-only", "c" )]
        public override HttpResponse MethodThreeLevel ( HttpRequest req ) => new HttpResponse ( "child" );
    }

    [RoutePrefix ( "/attr" )]
    private sealed class AttrAndPropertyPrefixModule : RouterModule {
        [RouteGet ( "/attr-prop" )]
        public HttpResponse AttrProp ( HttpRequest req ) => new HttpResponse ( "attr-prop" );
    }

    [RoutePrefix ( "/attr" )]
    private sealed class HasPrefixModule : RouterModule {
        public HasPrefixModule () {
            HasPrefix ( "/hasprop" );
        }

        [RouteGet ( "/attr-hasprop" )]
        public HttpResponse AttrHasProp ( HttpRequest req ) => new HttpResponse ( "attr-hasprop" );
    }

    [RoutePrefix ( "/attr" )]
    private sealed class AttributeOnlyPrefixModule : RouterModule {
        [RouteGet ( "/only-attr" )]
        public HttpResponse OnlyAttr ( HttpRequest req ) => new HttpResponse ( "only-attr" );
    }

    private sealed class PropertyOnlyPrefixModule : RouterModule {
        [RouteGet ( "/only-prop" )]
        public HttpResponse OnlyProp ( HttpRequest req ) => new HttpResponse ( "only-prop" );
    }

    [RoutePrefix ( "/base" )]
    private abstract class BasePrefixModule : RouterModule {
        [RouteGet ( "/base-route" )]
        public HttpResponse BaseRoute ( HttpRequest req ) => new HttpResponse ( "base-route" );
    }

    private sealed class DerivedPrefixModule : BasePrefixModule {
    }

    private sealed class ThrowingRequestHandler : RequestHandler {
        public override HttpResponse? Execute ( HttpRequest request, HttpContext context ) =>
            throw new InvalidOperationException ( "handler-boom" );
    }

    private sealed class CapturingRequestCloseHandler : HttpServerHandler {
        private readonly TaskCompletionSource<HttpServerExecutionResult> resultSource = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public Task<HttpServerExecutionResult> ResultTask => resultSource.Task;

        protected override void OnHttpRequestClose ( HttpServerExecutionResult result ) {
            resultSource.TrySetResult ( result );
        }
    }

    private sealed class NullClientAddressResolver : ForwardingResolver {
        private int callCount;

        public int CallCount => callCount;

        public IPAddress? LastConnectingAddress { get; private set; }

        public override IPAddress OnResolveClientAddress ( HttpRequest request, IPEndPoint connectingEndpoint ) {
            Interlocked.Increment ( ref callCount );
            LastConnectingAddress = connectingEndpoint.Address;
            return null!;
        }
    }

    private sealed class NullThenFixedClientAddressResolver : ForwardingResolver {
        private int callCount;

        public int CallCount => callCount;

        public IPAddress? FirstConnectingAddress { get; private set; }

        public override IPAddress OnResolveClientAddress ( HttpRequest request, IPEndPoint connectingEndpoint ) {
            int call = Interlocked.Increment ( ref callCount );
            FirstConnectingAddress ??= connectingEndpoint.Address;
            return call == 1 ? null! : IPAddress.Parse ( "203.0.113.9" );
        }
    }

    private sealed class FixedClientAddressResolver : ForwardingResolver {
        private readonly IPAddress address;
        private int callCount;

        public FixedClientAddressResolver ( IPAddress address ) {
            this.address = address;
        }

        public int CallCount => callCount;

        public override IPAddress OnResolveClientAddress ( HttpRequest request, IPEndPoint connectingEndpoint ) {
            Interlocked.Increment ( ref callCount );
            return address;
        }
    }

    private sealed class CollectingRequestCloseHandler : HttpServerHandler {
        private readonly object syncRoot = new ();
        private readonly List<HttpServerExecutionResult> results = [];

        public IReadOnlyList<HttpServerExecutionResult> Snapshot () {
            lock (syncRoot) {
                return results.ToArray ();
            }
        }

        protected override void OnHttpRequestClose ( HttpServerExecutionResult result ) {
            lock (syncRoot) {
                results.Add ( result );
            }
        }
    }

    private sealed class ConditionalForwardingResolver : ForwardingResolver {
        public override string OnResolveRequestHost ( HttpRequest request, string requestedHost ) =>
            request.Headers [ "X-Host-Mode" ] switch {
                "null" => null!,
                "empty" => string.Empty,
                _ => requestedHost
            };
    }

    private sealed class ThrowingForwardingResolver : ForwardingResolver {
        public override IPAddress OnResolveClientAddress ( HttpRequest request, IPEndPoint connectingEndpoint ) =>
            request.Headers [ "X-Throw" ] is null
                ? connectingEndpoint.Address
                : throw new FormatException ( "Invalid forwarded address." );
    }
}
