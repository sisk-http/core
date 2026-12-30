// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   RequestBagDisposeTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Entity;
using Sisk.Core.Http;
using Sisk.Core.Http.Handlers;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Routing;

namespace tests.Tests;

[TestClass]
public sealed class RequestBagDisposeTests {

    [TestMethod]
    public async Task RequestBagReplacedInHandler_DisposesOldAndNewValues () {
        var oldValue = new TrackingDisposable ();
        var newValue = new TrackingDisposable ();

        var started = StartServer ( router => {
            router.MapGet ( "/replace", ( HttpRequest req ) => {
                req.Context.RequestBag [ "old" ] = oldValue;
                req.Context.RequestBag = new TypedValueDictionary { [ "new" ] = newValue };
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 1, oldValue.DisposeCount, "Disposable from the replaced bag should be disposed once." );
        Assert.AreEqual ( 1, newValue.DisposeCount, "Disposable from the current bag should be disposed once." );
    }

    [TestMethod]
    public async Task RequestBagReplacedWithSharedInstance_DisposesSharedValueExactlyOnce () {
        var sharedValue = new TrackingDisposable ();
        var newOnlyValue = new TrackingDisposable ();

        var started = StartServer ( router => {
            router.MapGet ( "/replace-shared", ( HttpRequest req ) => {
                req.Context.RequestBag [ "shared" ] = sharedValue;
                // Carry the same disposable instance into the replacement bag, as a handler that
                // copies entries over to a new TypedValueDictionary would.
                req.Context.RequestBag = new TypedValueDictionary {
                    [ "shared" ] = sharedValue,
                    [ "new" ] = newOnlyValue
                };
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace-shared" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 1, sharedValue.DisposeCount, "Disposable shared between the replaced and current bags should be disposed exactly once." );
        Assert.AreEqual ( 1, newOnlyValue.DisposeCount, "Disposable present only in the current bag should be disposed once." );
    }

    [TestMethod]
    public async Task RequestBagReplacedTwice_DisposesAllBags () {
        var firstValue = new TrackingDisposable ();
        var secondValue = new TrackingDisposable ();
        var thirdValue = new TrackingDisposable ();

        var started = StartServer ( router => {
            router.MapGet ( "/replace-twice", ( HttpRequest req ) => {
                req.Context.RequestBag [ "first" ] = firstValue;
                req.Context.RequestBag = new TypedValueDictionary { [ "second" ] = secondValue };
                req.Context.RequestBag = new TypedValueDictionary { [ "third" ] = thirdValue };
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace-twice" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 1, firstValue.DisposeCount, "Disposable from the first bag should be disposed once." );
        Assert.AreEqual ( 1, secondValue.DisposeCount, "Disposable from the second bag should be disposed once." );
        Assert.AreEqual ( 1, thirdValue.DisposeCount, "Disposable from the current bag should be disposed once." );
    }

    [TestMethod]
    public async Task RequestBagReplacedInDeferredAction_DisposesOldAndNewValues () {
        var oldValue = new TrackingDisposable ();
        var newValue = new TrackingDisposable ();

        var started = StartServer ( router => {
            router.MapGet ( "/replace-deferred", ( HttpRequest req ) => {
                req.Context.RequestBag [ "old" ] = oldValue;
                req.Context.EnqueueDeferredAction ( () => {
                    req.Context.RequestBag = new TypedValueDictionary { [ "new" ] = newValue };
                } );
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace-deferred" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 1, oldValue.DisposeCount, "Disposable from the bag replaced in a deferred action should be disposed once." );
        Assert.AreEqual ( 1, newValue.DisposeCount, "Disposable from the deferred replacement bag should be disposed once." );
    }

    [TestMethod]
    public async Task RequestBagPopulatedOnContextBagCreatedAndReplaced_DisposesCreatedValue () {
        var createdValue = new TrackingDisposable ();
        var afterValue = new TrackingDisposable ();
        var handler = new RequestBagTestHandler { CreatedValue = createdValue };

        var started = StartServer ( router => {
            router.MapGet ( "/replace-created", ( HttpRequest req ) => {
                req.Context.RequestBag = new TypedValueDictionary { [ "after" ] = afterValue };
                return new HttpResponse ( "ok" );
            } );
        }, handler: handler );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace-created" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 1, createdValue.DisposeCount, "Disposable added in OnContextBagCreated should be disposed once." );
        Assert.AreEqual ( 1, afterValue.DisposeCount, "Disposable from the replacement bag should be disposed once." );
    }

    [TestMethod]
    public async Task RequestBagAssignedSameInstance_DoesNotDisposeEarlyAndDisposesOnceAtEnd () {
        var value = new TrackingDisposable ();
        int? disposeCountInsideHandler = null;

        var started = StartServer ( router => {
            router.MapGet ( "/same-bag", ( HttpRequest req ) => {
                req.Context.RequestBag [ "value" ] = value;
                req.Context.RequestBag = req.Context.RequestBag;
                disposeCountInsideHandler = value.DisposeCount;
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/same-bag" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 0, disposeCountInsideHandler, "Assigning the same bag should not dispose its values early." );
        Assert.AreEqual ( 1, value.DisposeCount, "Disposable should be disposed exactly once at session close." );
    }

    [TestMethod]
    public async Task RequestBagReplaced_WhenDisposeDisabled_DisposesNothing () {
        var oldValue = new TrackingDisposable ();
        var newValue = new TrackingDisposable ();

        var started = StartServer ( router => {
            router.MapGet ( "/replace-disabled", ( HttpRequest req ) => {
                req.Context.RequestBag [ "old" ] = oldValue;
                req.Context.RequestBag = new TypedValueDictionary { [ "new" ] = newValue };
                return new HttpResponse ( "ok" );
            } );
        }, disposeDisposableContextValues: false );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/replace-disabled" );
        await WaitClosedAsync ( started.Handler );

        Assert.AreEqual ( 0, oldValue.DisposeCount, "Nothing should be disposed when DisposeDisposableContextValues is false." );
        Assert.AreEqual ( 0, newValue.DisposeCount, "Nothing should be disposed when DisposeDisposableContextValues is false." );
    }

    [TestMethod]
    public async Task RequestBagSetNull_ThrowsAndKeepsCurrentBag () {
        var value = new TrackingDisposable ();
        Exception? captured = null;

        var started = StartServer ( router => {
            router.MapGet ( "/null-bag", ( HttpRequest req ) => {
                req.Context.RequestBag [ "value" ] = value;
                try {
                    req.Context.RequestBag = null!;
                }
                catch (Exception ex) {
                    captured = ex;
                }
                return new HttpResponse ( "ok" );
            } );
        } );
        using var host = started.Host;

        await GetOkAsync ( started.Port, "/null-bag" );
        await WaitClosedAsync ( started.Handler );

        Assert.IsInstanceOfType<ArgumentNullException> ( captured, "Assigning null to RequestBag should throw ArgumentNullException." );
        Assert.AreEqual ( 1, value.DisposeCount, "The previous bag should remain active and be disposed once." );
    }

    private static async Task GetOkAsync ( int port, string path ) {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds ( 10 ) };
        using HttpResponseMessage response = await client.GetAsync ( $"http://127.0.0.1:{port}{path}" );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
    }

    private static Task WaitClosedAsync ( RequestBagTestHandler handler ) {
        return handler.Closed.Task.WaitAsync ( TimeSpan.FromSeconds ( 10 ) );
    }

    private static int GetFreePort () {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }

    private static (HttpServerHostContext Host, int Port, RequestBagTestHandler Handler) StartServer (
        Action<Router> configureRouter,
        bool disposeDisposableContextValues = true,
        RequestBagTestHandler? handler = null
    ) {
        int port = GetFreePort ();
        handler ??= new RequestBagTestHandler ();

        var builder = HttpServer.CreateBuilder ()
            .UseListeningPort ( $"http://127.0.0.1:{port}/" )
            .UseConfiguration ( config => {
                config.ThrowExceptions = true;
                config.AccessLogsStream = null;
                config.ErrorsLogsStream = null;
                config.DisposeDisposableContextValues = disposeDisposableContextValues;
            } )
            .UseHandler ( handler )
            .UseRouter ( router => configureRouter ( router ) );

        if (string.Equals ( Environment.GetEnvironmentVariable ( "SISK_TEST_ENGINE" ), "Cadente", StringComparison.OrdinalIgnoreCase )) {
            builder.UseEngine ( new CadenteHttpServerEngine () );
        }

        var host = builder.Build ();
        host.Start ( verbose: false, preventHault: false );
        return (host, port, handler);
    }

    private sealed class TrackingDisposable : IDisposable {
        private int _disposeCount;

        public int DisposeCount => Volatile.Read ( ref _disposeCount );

        public void Dispose () {
            Interlocked.Increment ( ref _disposeCount );
        }
    }

    private sealed class RequestBagTestHandler : HttpServerHandler {
        private readonly TaskCompletionSource<bool> _closed = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public TaskCompletionSource<bool> Closed => _closed;

        public TrackingDisposable? CreatedValue { get; init; }

        protected override void OnContextBagCreated ( TypedValueDictionary contextBag ) {
            if (CreatedValue is not null) {
                contextBag [ "created" ] = CreatedValue;
            }
        }

        protected override void OnHttpRequestClose ( HttpServerExecutionResult result ) {
            _closed.TrySetResult ( true );
        }
    }
}
