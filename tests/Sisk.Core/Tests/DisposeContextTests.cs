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
