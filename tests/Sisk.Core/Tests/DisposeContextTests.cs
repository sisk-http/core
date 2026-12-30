// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   DisposeContextTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Entity;
using Sisk.Core.Http;
using Sisk.Core.Http.Handlers;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

/// <summary>
/// Regression tests for SISK-DISPOSE-CONTEXT-001: a throwing <see cref="IDisposable.Dispose"/>
/// in the request context must not skip the rest of the <c>HandleContext</c> finally block
/// (response close, <c>HttpRequestClose</c>, logging, <c>Monitor.Exit</c>, request disposal).
/// </summary>
[TestClass]
public sealed class DisposeContextTests {

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ThrowingContextDispose_DoesNotBreakRequest_AndCloses ( bool cadente ) {
        var throwing = new ThrowingDisposable ();
        var closeEvents = new ConcurrentQueue<string> ();
        var handler = new CapturingCloseHandler ( closeEvents );
        var errorWriter = new CapturingWriter ();
        var errorLog = new LogStream ( errorWriter );

        using var host = StartHost (
            cadente,
            asyncProcessing: true,
            handler,
            errorLog,
            router => {
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                router.MapGet ( "/dispose-throws", ( HttpRequest req ) => {
                    req.Context.RequestBag [ "throwing" ] = throwing;
                    req.Context.EnqueueDeferredAction ( () => throwing.UsedByDeferred = true );
                    return new HttpResponse ( "ok" );
                } );
            } );

        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );

        using var first = await client.GetAsync ( "/dispose-throws" );
        Assert.AreEqual ( HttpStatusCode.OK, first.StatusCode );
        Assert.AreEqual ( "ok", await first.Content.ReadAsStringAsync () );

        await WaitUntilAsync ( () => throwing.DisposeCalled && !closeEvents.IsEmpty );

        Assert.IsTrue ( throwing.DisposeCalled, "The throwing disposable should have been disposed." );
        Assert.IsTrue ( throwing.UsedByDeferred, "Deferred actions must run before disposal." );
        Assert.IsTrue (
            closeEvents.Any ( e => e.Contains ( "close" ) ),
            $"HttpRequestClose must still run after a throwing Dispose. Events: {string.Join ( " | ", closeEvents )}" );

        await errorLog.FlushAsync ();
        string errorText = string.Join ( "\n", errorWriter.Lines );
        StringAssert.Contains ( errorText, "dispose-boom" );

        using var second = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, second.StatusCode );
        Assert.AreEqual ( "ok", await second.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ThrowingContextDispose_WithSyncProcessing_ReleasesMonitor ( bool cadente ) {
        var throwing = new ThrowingDisposable ();
        var closeEvents = new ConcurrentQueue<string> ();
        var handler = new CapturingCloseHandler ( closeEvents );

        using var host = StartHost (
            cadente,
            asyncProcessing: false,
            handler,
            errorLog: null,
            router => {
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                router.MapGet ( "/dispose-throws", ( HttpRequest req ) => {
                    req.Context.RequestBag [ "throwing" ] = throwing;
                    return new HttpResponse ( "ok" );
                } );
            } );

        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );

        using var first = await client.GetAsync ( "/dispose-throws" );
        Assert.AreEqual ( HttpStatusCode.OK, first.StatusCode );
        Assert.AreEqual ( "ok", await first.Content.ReadAsStringAsync () );

        await WaitUntilAsync ( () => throwing.DisposeCalled && !closeEvents.IsEmpty );

        // With AsyncRequestProcessing=false the server serializes requests on a
        // Monitor; if Monitor.Exit were skipped this second request would hang.
        using var second = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, second.StatusCode );
        Assert.AreEqual ( "ok", await second.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ThrowingServedContentDispose_DoesNotBreakRequest ( bool cadente ) {
        var content = new ThrowingContent ();
        var closeEvents = new ConcurrentQueue<string> ();
        var handler = new CapturingCloseHandler ( closeEvents );
        var errorWriter = new CapturingWriter ();
        var errorLog = new LogStream ( errorWriter );

        using var host = StartHost (
            cadente,
            asyncProcessing: true,
            handler,
            errorLog,
            router => {
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                router.MapGet ( "/content-throws", ( HttpRequest req ) => new HttpResponse ( content ) );
            } );

        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );

        using var first = await client.GetAsync ( "/content-throws" );
        Assert.AreEqual ( HttpStatusCode.OK, first.StatusCode );
        Assert.AreEqual ( "content-ok", await first.Content.ReadAsStringAsync () );

        await WaitUntilAsync ( () => content.DisposeCalled && !closeEvents.IsEmpty );

        Assert.IsTrue ( content.DisposeCalled, "The served content should have been disposed." );
        Assert.IsTrue (
            closeEvents.Any ( e => e.Contains ( "close" ) ),
            $"HttpRequestClose must still run after a throwing content Dispose. Events: {string.Join ( " | ", closeEvents )}" );

        await errorLog.FlushAsync ();
        string errorText = string.Join ( "\n", errorWriter.Lines );
        StringAssert.Contains ( errorText, "content-dispose-boom" );

        using var second = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, second.StatusCode );
        Assert.AreEqual ( "ok", await second.Content.ReadAsStringAsync () );
    }

    // (2026-12-30, SISK-DISPOSE-CONTEXT-001 follow-up) HttpRequest.Dispose in the
    // inner finally disposes the SSE streaming entity; its unregistration event
    // is public user code and may throw. That must not escape HandleContext:
    // on Default it crashes the process after the 200 was sent, on Cadente it
    // drops the connection so the client never sees the response.
    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ThrowingSseUnregisterOnRequestDispose_DoesNotBreakRequest ( bool cadente ) {
        var closeEvents = new ConcurrentQueue<string> ();
        var handler = new CapturingCloseHandler ( closeEvents );
        var errorWriter = new CapturingWriter ();
        var errorLog = new LogStream ( errorWriter );

        using var host = StartHost (
            cadente,
            asyncProcessing: true,
            handler,
            errorLog,
            router => {
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                router.MapGet ( "/sse-throws", ( HttpRequest req ) => {
                    _ = req.GetEventSource ( identifier: "sse-" + Guid.NewGuid ().ToString ( "N" ) );
                    req.Context.HttpServer.EventSources.OnEventSourceUnregistration += ( _, _ ) =>
                        throw new InvalidOperationException ( "sse-unregister-boom" );
                    return new HttpResponse ( "ok" );
                } );
            } );

        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );

        using var first = await client.GetAsync ( "/sse-throws" );
        Assert.AreEqual ( HttpStatusCode.OK, first.StatusCode );
        // No body assertion: with a streaming entity active, HandleContext
        // intentionally skips the returned response content.

        await WaitUntilAsync ( () => !closeEvents.IsEmpty );

        Assert.IsTrue (
            closeEvents.Any ( e => e.Contains ( "close" ) ),
            $"HttpRequestClose must still run when the SSE unregister handler throws on request disposal. Events: {string.Join ( " | ", closeEvents )}" );

        // The request disposal (and its log entry) happens after HttpRequestClose
        // in the same finally, so wait for the log line instead of flushing early.
        await WaitUntilAsync ( () => errorWriter.Lines.Any ( l => l.Contains ( "sse-unregister-boom" ) ) );
        await errorLog.FlushAsync ();
        string errorText = string.Join ( "\n", errorWriter.Lines );
        StringAssert.Contains ( errorText, "sse-unregister-boom" );

        using var second = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, second.StatusCode );
        Assert.AreEqual ( "ok", await second.Content.ReadAsStringAsync () );
    }

    // (2026-12-30, SISK-DISPOSE-CONTEXT-001 follow-up) Same isolation for the
    // WebSocket streaming entity: HttpWebSocket.Dispose unregisters the socket
    // and raises the public OnWebSocketUnregister event, which may throw.
    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ThrowingWebSocketUnregisterOnRequestDispose_DoesNotBreakServer ( bool cadente ) {
        var closeEvents = new ConcurrentQueue<string> ();
        var handler = new CapturingCloseHandler ( closeEvents );
        var errorWriter = new CapturingWriter ();
        var errorLog = new LogStream ( errorWriter );

        using var host = StartHost (
            cadente,
            asyncProcessing: true,
            handler,
            errorLog,
            router => {
                router.MapGet ( "/ok", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                router.MapGet ( "/ws-throws", async ( HttpRequest req ) => {
                    _ = await req.GetWebSocketAsync ( identifier: "ws-" + Guid.NewGuid ().ToString ( "N" ) );
                    req.Context.HttpServer.WebSockets.OnWebSocketUnregister += ( _, _ ) =>
                        throw new InvalidOperationException ( "ws-unregister-boom" );
                    return new HttpResponse ( "ok" );
                } );
            } );

        var wsUri = new UriBuilder ( new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] ) ) {
            Scheme = "ws",
            Path = "/ws-throws"
        }.Uri;

        using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );
        using var wsClient = new ClientWebSocket ();
        await wsClient.ConnectAsync ( wsUri, cts.Token );
        Assert.AreEqual ( WebSocketState.Open, wsClient.State );

        await WaitUntilAsync ( () => !closeEvents.IsEmpty );

        Assert.IsTrue (
            closeEvents.Any ( e => e.Contains ( "close" ) ),
            $"HttpRequestClose must still run when the WebSocket unregister handler throws on request disposal. Events: {string.Join ( " | ", closeEvents )}" );

        // The request disposal (and its log entry) happens after HttpRequestClose
        // in the same finally, so wait for the log line instead of flushing early.
        await WaitUntilAsync ( () => errorWriter.Lines.Any ( l => l.Contains ( "ws-unregister-boom" ) ) );
        await errorLog.FlushAsync ();
        string errorText = string.Join ( "\n", errorWriter.Lines );
        StringAssert.Contains ( errorText, "ws-unregister-boom" );

        using var client = TestHost.CreateClient ( host );
        client.Timeout = TimeSpan.FromSeconds ( 10 );
        using var second = await client.GetAsync ( "/ok" );
        Assert.AreEqual ( HttpStatusCode.OK, second.StatusCode );
        Assert.AreEqual ( "ok", await second.Content.ReadAsStringAsync () );
    }

    private static HttpServerHostContext StartHost (
        bool cadente,
        bool asyncProcessing,
        CapturingCloseHandler handler,
        LogStream? errorLog,
        Action<Router> setup ) {
        var router = new Router ();
        setup ( router );

        var builder = HttpServer.CreateBuilder ( ListeningPort.GetRandomPort ().Port )
            .UseConfiguration ( config => {
                config.ThrowExceptions = false;
                config.AsyncRequestProcessing = asyncProcessing;
                config.DisposeDisposableContextValues = true;
                config.AccessLogsStream = LogStream.Empty;
                if (errorLog is not null)
                    config.ErrorsLogsStream = errorLog;
            } )
            .UseRouter ( router );

        if (cadente)
            builder.UseEngine ( new CadenteHttpServerEngine () );

        var host = builder.Build ();
        host.HttpServer.RegisterHandler ( handler );
        host.Start ( verbose: false, preventHault: false );
        return host;
    }

    private static async Task WaitUntilAsync ( Func<bool> condition, int timeoutMs = 5000 ) {
        var sw = System.Diagnostics.Stopwatch.StartNew ();
        while (!condition () && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay ( 20 );
    }

    private sealed class CapturingCloseHandler : HttpServerHandler {
        private readonly ConcurrentQueue<string> _closeEvents;

        public CapturingCloseHandler ( ConcurrentQueue<string> closeEvents ) {
            _closeEvents = closeEvents;
        }

        protected override void OnHttpRequestClose ( HttpServerExecutionResult result ) {
            _closeEvents.Enqueue ( $"close status={result.Status} ex={result.ServerException?.GetType ().Name ?? "<none>"}" );
        }

        protected override void OnException ( Exception exception ) {
            _closeEvents.Enqueue ( $"handler-exception {exception.GetType ().Name}: {exception.Message}" );
        }
    }

    private sealed class ThrowingDisposable : IDisposable {
        public bool DisposeCalled { get; private set; }
        public bool UsedByDeferred { get; set; }

        public void Dispose () {
            DisposeCalled = true;
            throw new InvalidOperationException ( "dispose-boom" );
        }
    }

    private sealed class ThrowingContent : HttpContent {
        public bool DisposeCalled { get; private set; }

        public ThrowingContent () {
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue ( "text/plain" );
        }

        protected override Task SerializeToStreamAsync ( Stream stream, System.Net.TransportContext? context ) {
            return SerializeToStreamAsync ( stream, context, default );
        }

        protected override async Task SerializeToStreamAsync ( Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken ) {
            byte[] bytes = Encoding.UTF8.GetBytes ( "content-ok" );
            await stream.WriteAsync ( bytes, cancellationToken );
        }

        protected override void SerializeToStream ( Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken ) {
            byte[] bytes = Encoding.UTF8.GetBytes ( "content-ok" );
            stream.Write ( bytes, 0, bytes.Length );
        }

        protected override Stream CreateContentReadStream ( CancellationToken cancellationToken ) {
            return new MemoryStream ( Encoding.UTF8.GetBytes ( "content-ok" ) );
        }

        protected override Task<Stream> CreateContentReadStreamAsync () {
            return Task.FromResult<Stream> ( CreateContentReadStream ( default ) );
        }

        protected override Task<Stream> CreateContentReadStreamAsync ( CancellationToken cancellationToken ) {
            return Task.FromResult<Stream> ( CreateContentReadStream ( cancellationToken ) );
        }

        protected override bool TryComputeLength ( out long length ) {
            length = Encoding.UTF8.GetByteCount ( "content-ok" );
            return true;
        }

        protected override void Dispose ( bool disposing ) {
            DisposeCalled = true;
            throw new InvalidOperationException ( "content-dispose-boom" );
        }
    }

    private sealed class CapturingWriter : TextWriter {
        public readonly ConcurrentQueue<string> Lines = new ();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write ( char value ) {
        }

        public override void Write ( string? value ) {
            if (value is not null)
                Lines.Enqueue ( value );
        }

        public override void WriteLine ( string? value ) {
            Lines.Enqueue ( value ?? string.Empty );
        }
    }
}
