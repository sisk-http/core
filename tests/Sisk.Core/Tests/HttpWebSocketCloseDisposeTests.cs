using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sisk.Core.Http;
using Sisk.Core.Http.Engine;
using Sisk.Core.Http.Streams;

namespace tests.Tests;

[TestClass]
public sealed class HttpWebSocketCloseDisposeTests {
    [TestMethod]
    public async Task CloseAsyncThenDispose_DisposesEngineWebSocketOnce () {
        using var server = new HttpServer ();
        var engine = new FakeEngineWebSocket ();
        var ws = CreateWebSocket ( engine, server );

        HttpResponse response = await ws.CloseAsync ();
        ws.Dispose ();

        Assert.IsNotNull ( response );
        Assert.AreEqual ( 1, engine.CloseOutputCount );
        Assert.AreEqual ( 1, engine.DisposeCount );
        Assert.AreEqual ( WebSocketState.Closed, engine.State );
        Assert.IsTrue ( ws.IsClosed );
    }

    [TestMethod]
    public void DisposeOnly_DisposesEngineWebSocketOnce () {
        using var server = new HttpServer ();
        var engine = new FakeEngineWebSocket ();
        var ws = CreateWebSocket ( engine, server );

        ws.Dispose ();
        ws.Dispose ();

        Assert.AreEqual ( 0, engine.CloseOutputCount );
        Assert.AreEqual ( 1, engine.DisposeCount );
        Assert.AreEqual ( WebSocketState.Closed, engine.State );
        Assert.IsTrue ( ws.IsClosed );
    }

    [TestMethod]
    public async Task CloseAsyncTwiceThenDispose_DisposesEngineWebSocketOnce () {
        using var server = new HttpServer ();
        var engine = new FakeEngineWebSocket ();
        var ws = CreateWebSocket ( engine, server );

        HttpResponse first = await ws.CloseAsync ();
        HttpResponse second = await ws.CloseAsync ();
        ws.Dispose ();

        Assert.IsNotNull ( first );
        Assert.IsNotNull ( second );
        Assert.AreEqual ( 1, engine.CloseOutputCount );
        Assert.AreEqual ( 1, engine.DisposeCount );
        Assert.AreEqual ( WebSocketState.Closed, engine.State );
        Assert.IsTrue ( ws.IsClosed );
    }

    private static HttpWebSocket CreateWebSocket ( FakeEngineWebSocket engine, HttpServer server ) {
        var ws = (HttpWebSocket) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpWebSocket ) );
        var request = (HttpRequest) RuntimeHelpers.GetUninitializedObject ( typeof ( HttpRequest ) );
        SetField ( request, "baseServer", server );

        var pingPolicy = Activator.CreateInstance ( typeof ( HttpStreamPingPolicy ),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [ ws ], null )!;

        SetField ( ws, "ctx", engine );
        SetField ( ws, "request", request );
        SetField ( ws, "pingPolicy", pingPolicy );
        SetField ( ws, "sendSemaphore", new SemaphoreSlim ( 1 ) );
        SetField ( ws, "receiveSemaphore", new SemaphoreSlim ( 1 ) );
        SetField ( ws, "receiveBuffer", new byte [ 1024 ] );
        SetField ( ws, "isDisposed", false );
        SetField ( ws, "wasServerClosed", false );

        return ws;
    }

    private static void SetField ( object target, string name, object? value ) {
        var field = target.GetType ().GetField ( name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
        Assert.IsNotNull ( field, $"Field '{name}' was not found on {target.GetType ().Name}." );
        field!.SetValue ( target, value );
    }

    private sealed class FakeEngineWebSocket : HttpServerEngineWebSocket {
        private int disposeCount;
        private WebSocketState _state = WebSocketState.Open;

        public int DisposeCount => disposeCount;
        public int CloseOutputCount { get; private set; }
        public override WebSocketState State => _state;

        public override Task CloseOutputAsync ( WebSocketCloseStatus closeStatus, string? reason, CancellationToken cancellationToken ) {
            CloseOutputCount++;
            _state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override Task CloseAsync ( WebSocketCloseStatus closeStatus, string? reason, CancellationToken cancellationToken ) {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync ( Memory<byte> buffer, CancellationToken cancellationToken ) {
            return new ValueTask<ValueWebSocketReceiveResult> (
                new ValueWebSocketReceiveResult ( 0, WebSocketMessageType.Close, true ) );
        }

        public override ValueTask SendAsync ( ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken ) {
            return default;
        }

        public override void Dispose () {
            Interlocked.Increment ( ref disposeCount );
            _state = WebSocketState.Closed;
            base.Dispose ();
        }
    }
}
