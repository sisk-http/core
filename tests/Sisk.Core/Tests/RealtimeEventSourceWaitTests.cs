using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Sisk.Core.Http;
using Sisk.Core.Http.Engine;
using Sisk.Core.Http.Streams;

namespace tests.Tests;

[TestClass]
public sealed class RealtimeEventSourceWaitTests {
    // Real (never started) servers only: an uninitialized HttpServer crashes the test
    // host from its finalizer, because Dispose dereferences fields it never got.
    // 2026-12-31: disposed deterministically at class cleanup instead of relying
    // on GC.SuppressFinalize or the shared Server.Instance host.
    private static readonly List<HttpServer> testServers = [];

    [ClassCleanup]
    public static void ClassCleanup () {
        foreach (HttpServer server in testServers) {
            server.Dispose ();
        }
        testServers.Clear ();
    }

    private static HttpServer CreateHostServer () {
        var server = new HttpServer ();
        testServers.Add ( server );
        return server;
    }

    [TestMethod]
    public async Task WaitForFailAsync_CancellingOneWaiter_DoesNotCancelOthersOrPoisonFutureWaits () {
        using var stream = new MemoryStream ();
        using var source = CreateSource ( stream, identifier: null );
        using var cts = new CancellationTokenSource ();

        Task cancelledWaiter = source.WaitForFailAsync ( cts.Token );
        Task pendingWaiter = source.WaitForFailAsync ( CancellationToken.None );
        Task timeoutWaiter = source.WaitForFailAsync ( TimeSpan.FromSeconds ( 30 ) );

        cts.Cancel ();

        await AssertThrowsTaskCanceledAsync ( () => cancelledWaiter.WaitAsync ( TimeSpan.FromSeconds ( 5 ) ) );
        Assert.IsFalse ( pendingWaiter.IsCompleted, "Cancelling one waiter must not complete the other waiters." );
        Assert.IsFalse ( timeoutWaiter.IsCompleted, "Cancelling one waiter must not complete the timeout waiter." );
        Assert.IsTrue ( source.IsActive, "Cancelling a waiter must not deactivate the connection." );
        Assert.IsTrue ( await source.SendAsync ( "after-cancel" ), "SendAsync must keep working after a waiter is cancelled." );

        Task freshWaiter = source.WaitForFailAsync ( CancellationToken.None );
        Assert.IsFalse ( freshWaiter.IsCompleted, "A new waiter after a cancellation must pend until real termination." );

        source.Dispose ();

        await pendingWaiter.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
        await timeoutWaiter.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
        await freshWaiter.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
        Assert.IsFalse ( source.IsActive );
        Assert.IsFalse ( await source.SendAsync ( "after-dispose" ) );
    }

    [TestMethod]
    public async Task WaitForFailAsync_Timeout_DoesNotPoisonLaterWaits () {
        using var stream = new MemoryStream ();
        using var source = CreateSource ( stream, identifier: null );

        await AssertThrowsTaskCanceledAsync (
            () => source.WaitForFailAsync ( TimeSpan.FromMilliseconds ( 150 ) ).WaitAsync ( TimeSpan.FromSeconds ( 5 ) ) );

        Assert.IsTrue ( source.IsActive, "A timed-out wait must not deactivate the connection." );
        Assert.IsTrue ( await source.SendAsync ( "after-timeout" ), "SendAsync must keep working after a timed-out wait." );

        Task pendingWaiter = source.WaitForFailAsync ( CancellationToken.None );
        Assert.IsFalse ( pendingWaiter.IsCompleted, "A waiter started after a timeout must pend until real termination." );

        source.Dispose ();

        await pendingWaiter.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
    }

    [TestMethod]
    public async Task RegisterEventSource_BlockedDuplicateClose_DoesNotBlockCollectionReads () {
        var collection = CreateCollection ();
        using var duplicateStream = new ControlledStream { BlockFirstFlush = true };
        using var duplicate = CreateSource ( duplicateStream, identifier: "dup" );
        using var replacementStream = new MemoryStream ();
        using var replacement = CreateSource ( replacementStream, identifier: "dup" );

        Register ( collection, duplicate );
        Assert.AreSame ( duplicate, collection.GetByIdentifier ( "dup" ) );

        Task registerTask = Task.Run ( () => Register ( collection, replacement ) );
        try {
            await duplicateStream.FlushEntered.Task.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );

            // While the duplicate's Close is blocked flushing to its client stream,
            // collection reads must still complete instead of waiting on the lock.
            HttpRequestEventSource? found = await Task.Run ( () => collection.GetByIdentifier ( "dup" ) )
                .WaitAsync ( TimeSpan.FromSeconds ( 2 ) );
            // GetByIdentifier returns the first match; the duplicate is still first while
            // its close is blocked, but the read itself must not wait on that close.
            Assert.AreSame ( duplicate, found );

            int count = await Task.Run ( () => collection.Count ).WaitAsync ( TimeSpan.FromSeconds ( 2 ) );
            Assert.AreEqual ( 2, count );

            HttpRequestEventSource [] all = await Task.Run ( () => collection.All () ).WaitAsync ( TimeSpan.FromSeconds ( 2 ) );
            CollectionAssert.Contains ( all, replacement );
            // Close() marks the duplicate inactive before flushing, so active-only
            // views already exclude it while its blocked close is still in flight.
            Assert.AreEqual ( 1, all.Length );

            int enumerated = await Task.Run ( () => {
                int seen = 0;
                foreach (var _ in collection) {
                    seen++;
                }
                return seen;
            } ).WaitAsync ( TimeSpan.FromSeconds ( 2 ) );
            Assert.AreEqual ( 1, enumerated );
        }
        finally {
            duplicateStream.ReleaseFlush.TrySetResult ();
            await registerTask.WaitAsync ( TimeSpan.FromSeconds ( 5 ) );
        }

        Assert.IsFalse ( duplicate.IsActive, "The duplicate must be closed once its blocked flush is released." );
        Assert.IsTrue ( replacement.IsActive );
        Assert.AreSame ( replacement, collection.GetByIdentifier ( "dup" ) );
        Assert.AreEqual ( 1, collection.Count );
    }

    private static HttpRequestEventSource CreateSource ( Stream stream, string? identifier ) {
        var source = (HttpRequestEventSource) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpRequestEventSource ) );
        var ping = Activator.CreateInstance ( typeof ( HttpStreamPingPolicy ),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [ source ], null )!;

        foreach (var (name, value) in new (string, object) [] {
            ("res", new FakeResponse ( stream )),
            ("flushLock", new SemaphoreSlim ( 1, 1 )),
            ("sendQueue", new ConcurrentQueue<string> ()),
            ("disposeLock", new object ()),
            ("sseTerminationSource", new TaskCompletionSource ()),
            ("pingPolicy", ping),
            ("hostServer", CreateHostServer ())
        }) {
            typeof ( HttpRequestEventSource ).GetField ( name, BindingFlags.Instance | BindingFlags.NonPublic )!
                .SetValue ( source, value );
        }

        typeof ( HttpRequestEventSource ).GetProperty ( "Identifier", BindingFlags.Instance | BindingFlags.Public )!
            .GetSetMethod ( nonPublic: true )!.Invoke ( source, [ identifier ] );

        return source;
    }

    private static async Task AssertThrowsTaskCanceledAsync ( Func<Task> action ) {
        try {
            await action ();
        }
        catch (OperationCanceledException) {
            return;
        }
        Assert.Fail ( "Expected the wait to end with TaskCanceledException/OperationCanceledException." );
    }

    private static HttpEventSourceCollection CreateCollection () {
        // The collection constructor is internal and tests have no InternalsVisibleTo;
        // build it uninitialized and provide the list backing field directly.
        var collection = (HttpEventSourceCollection) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpEventSourceCollection ) );
        typeof ( HttpEventSourceCollection )
            .GetField ( "_eventSources", BindingFlags.Instance | BindingFlags.NonPublic )!
            .SetValue ( collection, new List<HttpRequestEventSource> () );
        return collection;
    }

    private static void Register ( HttpEventSourceCollection collection, HttpRequestEventSource source ) {
        // Point Dispose-time unregistration at this isolated collection instead of the
        // shared test server collection, mirroring the production constructor wiring.
        // Must happen before registration so closing a duplicate unregisters it here.
        var hostServer = CreateHostServer ();
        typeof ( HttpServer )
            .GetField ( "_eventCollection", BindingFlags.Instance | BindingFlags.NonPublic )!
            .SetValue ( hostServer, collection );
        typeof ( HttpRequestEventSource )
            .GetField ( "hostServer", BindingFlags.Instance | BindingFlags.NonPublic )!
            .SetValue ( source, hostServer );

        typeof ( HttpEventSourceCollection )
            .GetMethod ( "RegisterEventSource", BindingFlags.Instance | BindingFlags.NonPublic )!
            .Invoke ( collection, [ source ] );
    }

    private sealed class ControlledStream : MemoryStream {
        public bool BlockFirstFlush { get; init; }
        public TaskCompletionSource FlushEntered { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );
        public TaskCompletionSource ReleaseFlush { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );
        public ConcurrentQueue<string> Writes { get; } = new ();
        private int flushCount;

        public override void Write ( byte [] buffer, int offset, int count ) => Write ( buffer.AsSpan ( offset, count ) );

        public override void Write ( ReadOnlySpan<byte> buffer ) => Writes.Enqueue ( Encoding.UTF8.GetString ( buffer ) );

        public override ValueTask WriteAsync ( ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default ) {
            Write ( buffer.Span );
            return ValueTask.CompletedTask;
        }

        public override void Flush () => FlushAsync ( CancellationToken.None ).GetAwaiter ().GetResult ();

        public override async Task FlushAsync ( CancellationToken cancellationToken ) {
            if (Interlocked.Increment ( ref flushCount ) == 1 && BlockFirstFlush) {
                FlushEntered.TrySetResult ();
                await ReleaseFlush.Task.WaitAsync ( TimeSpan.FromSeconds ( 5 ), cancellationToken );
            }
        }
    }

    private sealed class FakeResponse ( Stream stream ) : HttpServerEngineContextResponse {
        public override int StatusCode { get; set; } = 200;
        public override string StatusDescription { get; set; } = "OK";
        public override bool KeepAlive { get; set; }
        public override bool SendChunked { get; set; }
        public override long ContentLength64 { get; set; }
        public override string? ContentType { get; set; }
        public override IHttpEngineHeaderList Headers => throw new NotSupportedException ();
        public override Stream OutputStream => stream;
        public override void AppendHeader ( string name, string value ) { }
        public override void Abort () { }
        public override void Close () { }
        public override void Dispose () { }
    }
}
