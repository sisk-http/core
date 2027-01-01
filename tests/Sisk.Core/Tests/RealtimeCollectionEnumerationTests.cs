using System.Collections;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sisk.Core.Http;
using Sisk.Core.Http.Engine;
using Sisk.Core.Http.Streams;

namespace tests.Tests;

[TestClass]
public sealed class RealtimeCollectionEnumerationTests {
    [TestMethod]
    public void WebSocketEnumeration_SurvivesUnregisterAndRegisterDuringEnumeration () {
        using var server = new HttpServer ();
        HttpWebSocketConnectionCollection collection = server.WebSockets;
        HttpWebSocket first = CreateWebSocket ( server, "ws-first" );
        HttpWebSocket second = CreateWebSocket ( server, "ws-second" );
        HttpWebSocket third = CreateWebSocket ( server, "ws-third" );

        RegisterWebSocket ( collection, first );
        RegisterWebSocket ( collection, second );

        using IEnumerator<HttpWebSocket> enumerator = collection.GetEnumerator ();
        Assert.IsTrue ( enumerator.MoveNext () );
        Assert.AreSame ( first, enumerator.Current );

        UnregisterWebSocket ( collection, first );
        RegisterWebSocket ( collection, third );

        var seen = new List<HttpWebSocket> { enumerator.Current };
        while (enumerator.MoveNext ())
            seen.Add ( enumerator.Current );

        CollectionAssert.AreEqual ( new [] { first, second }, seen );
        Assert.AreEqual ( 2, collection.Count );
        Assert.AreEqual ( 2, collection.ActiveConnections );
        CollectionAssert.AreEqual ( new [] { second, third }, collection.All () );
        Assert.AreSame ( third, collection.GetByIdentifier ( "ws-third" ) );
        CollectionAssert.AreEqual ( new [] { second }, collection.Find ( id => id == "ws-second" ) );

        // The non-generic enumerator must also be a snapshot.
        IEnumerator nonGeneric = ((IEnumerable) collection).GetEnumerator ();
        Assert.IsTrue ( nonGeneric.MoveNext () );
        UnregisterWebSocket ( collection, second );
        Assert.IsTrue ( nonGeneric.MoveNext () );
        Assert.AreSame ( third, nonGeneric.Current );
        Assert.IsFalse ( nonGeneric.MoveNext () );
    }

    [TestMethod]
    public void EventSourceEnumeration_SurvivesUnregisterAndRegisterDuringEnumeration () {
        using var server = new HttpServer ();
        HttpEventSourceCollection collection = server.EventSources;
        HttpRequestEventSource first = CreateEventSource ( server, "sse-first" );
        HttpRequestEventSource second = CreateEventSource ( server, "sse-second" );
        HttpRequestEventSource third = CreateEventSource ( server, "sse-third" );

        RegisterEventSource ( collection, first );
        RegisterEventSource ( collection, second );

        using IEnumerator<HttpRequestEventSource> enumerator = collection.GetEnumerator ();
        Assert.IsTrue ( enumerator.MoveNext () );
        Assert.AreSame ( first, enumerator.Current );

        UnregisterEventSource ( collection, first );
        RegisterEventSource ( collection, third );

        var seen = new List<HttpRequestEventSource> { enumerator.Current };
        while (enumerator.MoveNext ())
            seen.Add ( enumerator.Current );

        CollectionAssert.AreEqual ( new [] { first, second }, seen );
        Assert.AreEqual ( 2, collection.Count );
        Assert.AreEqual ( 2, collection.ActiveConnections );
        CollectionAssert.AreEqual ( new [] { second, third }, collection.All () );
        Assert.AreSame ( third, collection.GetByIdentifier ( "sse-third" ) );
        CollectionAssert.AreEqual ( new [] { second }, collection.Find ( id => id == "sse-second" ) );

        IEnumerator nonGeneric = ((IEnumerable) collection).GetEnumerator ();
        Assert.IsTrue ( nonGeneric.MoveNext () );
        UnregisterEventSource ( collection, second );
        Assert.IsTrue ( nonGeneric.MoveNext () );
        Assert.AreSame ( third, nonGeneric.Current );
        Assert.IsFalse ( nonGeneric.MoveNext () );
    }

    [TestMethod]
    public async Task WebSocketReaders_DoNotThrowUnderConcurrentMutation () {
        using var server = new HttpServer ();
        HttpWebSocketConnectionCollection collection = server.WebSockets;
        using var cancellation = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );

        Task mutator = Task.Run ( () => {
            int iteration = 0;
            while (!cancellation.IsCancellationRequested) {
                HttpWebSocket ws = CreateWebSocket ( server, $"ws-{iteration++ % 4}" );
                // Register directly on the live list: RegisterWebSocket would Dispose duplicates and is not needed here.
                lock (GetWebSocketList ( collection ))
                    GetWebSocketList ( collection ).Add ( ws );
                lock (GetWebSocketList ( collection ))
                    GetWebSocketList ( collection ).Remove ( ws );
                ws.Dispose ();
            }
        } );

        Task reader = Task.Run ( () => {
            while (!cancellation.IsCancellationRequested) {
                _ = collection.Count;
                _ = collection.ActiveConnections;
                _ = collection.All ();
                _ = collection.Find ( _ => true );
                _ = collection.GetByIdentifier ( "ws-1" );
                foreach (HttpWebSocket _ws in collection) {
                }
            }
        } );

        await Task.Delay ( 300 );
        cancellation.Cancel ();
        await Task.WhenAll ( mutator, reader ).WaitAsync ( TimeSpan.FromSeconds ( 10 ) );
    }

    [TestMethod]
    public async Task EventSourceReaders_DoNotThrowUnderConcurrentMutation () {
        using var server = new HttpServer ();
        HttpEventSourceCollection collection = server.EventSources;
        using var cancellation = new CancellationTokenSource ( TimeSpan.FromSeconds ( 10 ) );

        Task mutator = Task.Run ( () => {
            int iteration = 0;
            while (!cancellation.IsCancellationRequested) {
                HttpRequestEventSource source = CreateEventSource ( server, $"sse-{iteration++ % 4}" );
                lock (GetEventSourceList ( collection ))
                    GetEventSourceList ( collection ).Add ( source );
                lock (GetEventSourceList ( collection ))
                    GetEventSourceList ( collection ).Remove ( source );
                source.Dispose ();
            }
        } );

        Task reader = Task.Run ( () => {
            while (!cancellation.IsCancellationRequested) {
                _ = collection.Count;
                _ = collection.ActiveConnections;
                _ = collection.All ();
                _ = collection.Find ( _ => true );
                _ = collection.GetByIdentifier ( "sse-1" );
                foreach (HttpRequestEventSource _source in collection) {
                }
            }
        } );

        await Task.Delay ( 300 );
        cancellation.Cancel ();
        await Task.WhenAll ( mutator, reader ).WaitAsync ( TimeSpan.FromSeconds ( 10 ) );
    }

    private static HttpWebSocket CreateWebSocket ( HttpServer server, string identifier ) {
        var ws = (HttpWebSocket) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpWebSocket ) );
        var request = (HttpRequest) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpRequest ) );
        SetField ( request, "baseServer", server );

        var pingPolicy = Activator.CreateInstance ( typeof ( HttpStreamPingPolicy ),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [ ws ], null )!;

        SetField ( ws, "ctx", new FakeEngineWebSocket () );
        SetField ( ws, "request", request );
        SetField ( ws, "pingPolicy", pingPolicy );
        SetField ( ws, "sendSemaphore", new SemaphoreSlim ( 1 ) );
        SetField ( ws, "receiveSemaphore", new SemaphoreSlim ( 1 ) );
        SetField ( ws, "receiveBuffer", new byte [ 1024 ] );
        SetField ( ws, "_identifier", identifier );
        SetField ( ws, "isDisposed", false );
        SetField ( ws, "wasServerClosed", false );

        return ws;
    }

    private static HttpRequestEventSource CreateEventSource ( HttpServer server, string identifier ) {
        var source = (HttpRequestEventSource) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpRequestEventSource ) );
        var ping = Activator.CreateInstance ( typeof ( HttpStreamPingPolicy ),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [ source ], null )!;

        SetField ( source, "res", new FakeResponse ( new MemoryStream () ) );
        SetField ( source, "flushLock", new SemaphoreSlim ( 1, 1 ) );
        SetField ( source, "sendQueue", new ConcurrentQueue<string> () );
        SetField ( source, "disposeLock", new object () );
        SetField ( source, "sseTerminationSource", new TaskCompletionSource () );
        SetField ( source, "pingPolicy", ping );
        SetField ( source, "hostServer", server );
        SetField ( source, "<Identifier>k__BackingField", identifier );
        SetField ( source, "isClosed", false );
        SetField ( source, "isDisposed", false );

        return source;
    }

    private static void RegisterWebSocket ( HttpWebSocketConnectionCollection collection, HttpWebSocket ws ) {
        InvokeInternal ( collection, "RegisterWebSocket", ws );
    }

    private static void UnregisterWebSocket ( HttpWebSocketConnectionCollection collection, HttpWebSocket ws ) {
        InvokeInternal ( collection, "UnregisterWebSocket", ws );
    }

    private static void RegisterEventSource ( HttpEventSourceCollection collection, HttpRequestEventSource source ) {
        InvokeInternal ( collection, "RegisterEventSource", source );
    }

    private static void UnregisterEventSource ( HttpEventSourceCollection collection, HttpRequestEventSource source ) {
        InvokeInternal ( collection, "UnregisterEventSource", source );
    }

    private static List<HttpWebSocket> GetWebSocketList ( HttpWebSocketConnectionCollection collection ) {
        return (List<HttpWebSocket>) typeof ( HttpWebSocketConnectionCollection )
            .GetField ( "_ws", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )!
            .GetValue ( collection )!;
    }

    private static List<HttpRequestEventSource> GetEventSourceList ( HttpEventSourceCollection collection ) {
        return (List<HttpRequestEventSource>) typeof ( HttpEventSourceCollection )
            .GetField ( "_eventSources", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )!
            .GetValue ( collection )!;
    }

    private static void InvokeInternal ( object target, string methodName, object argument ) {
        MethodInfo method = target.GetType ().GetMethod ( methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )!;
        Assert.IsNotNull ( method, $"Method '{methodName}' was not found on {target.GetType ().Name}." );
        method!.Invoke ( target, [ argument ] );
    }

    private static void SetField ( object target, string name, object? value ) {
        var field = target.GetType ().GetField ( name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
        Assert.IsNotNull ( field, $"Field '{name}' was not found on {target.GetType ().Name}." );
        field!.SetValue ( target, value );
    }

    private sealed class FakeEngineWebSocket : HttpServerEngineWebSocket {
        public override System.Net.WebSockets.WebSocketState State => System.Net.WebSockets.WebSocketState.Open;

        public override Task CloseOutputAsync ( System.Net.WebSockets.WebSocketCloseStatus closeStatus, string? reason, CancellationToken cancellationToken ) {
            return Task.CompletedTask;
        }

        public override Task CloseAsync ( System.Net.WebSockets.WebSocketCloseStatus closeStatus, string? reason, CancellationToken cancellationToken ) {
            return Task.CompletedTask;
        }

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync ( Memory<byte> buffer, CancellationToken cancellationToken ) {
            return new ValueTask<ValueWebSocketReceiveResult> (
                new ValueWebSocketReceiveResult ( 0, System.Net.WebSockets.WebSocketMessageType.Close, true ) );
        }

        public override ValueTask SendAsync ( ReadOnlyMemory<byte> buffer, System.Net.WebSockets.WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken ) {
            return default;
        }

        public override void Dispose () {
            base.Dispose ();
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
