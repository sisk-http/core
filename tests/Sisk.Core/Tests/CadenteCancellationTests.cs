using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;

namespace tests.Tests;

[TestClass]
public sealed class CadenteCancellationTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [DataTestMethod]
    [DataRow ( "GET", "", "" )]
    [DataRow ( "POST", "Content-Length: 1\r\n", "A" )]
    [DataRow ( "POST", "Transfer-Encoding: chunked\r\n", "1\r\nA\r\n0\r\n\r\n" )]
    public async Task ClientReset_CancelsWaitingHandlerWithoutIo ( string method, string framing, string body ) {
        var entered = new TaskCompletionSource<CancellationToken> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var release = new TaskCompletionSource<bool> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new TestHandler ( async context => {
            CancellationToken token = context.Client.DisconnectToken;
            if (context.Request.HasBody)
                await context.Request.GetRequestStream ().CopyToAsync ( Stream.Null, token );

            entered.TrySetResult ( token );
            await Task.WhenAny ( Task.Delay ( Timeout.InfiniteTimeSpan, token ), release.Task );
        } );
        using var host = CreateHost ( handler, out int port );
        using var client = await ConnectAndSendAsync ( port, method, framing, body );

        try {
            CancellationToken token = await entered.Task.WaitAsync ( IoTimeout );
            var canceled = new TaskCompletionSource<bool> ( TaskCreationOptions.RunContinuationsAsynchronously );
            using CancellationTokenRegistration registration = token.Register ( () => canceled.TrySetResult ( true ) );
            // 2026-12-15: Closing TcpClient first shuts down its NetworkStream gracefully instead of sending RST.
            client.Client.Close ( 0 );

            Assert.IsTrue ( await canceled.Task.WaitAsync ( IoTimeout ) );
        }
        finally {
            release.TrySetResult ( true );
        }
    }

    [TestMethod]
    public async Task PeerHalfClose_StillReceivesResponse () {
        var entered = new TaskCompletionSource<CancellationToken> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var release = new TaskCompletionSource<bool> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new TestHandler ( async context => {
            entered.TrySetResult ( context.Client.DisconnectToken );
            await release.Task;
            await WriteResponseAsync ( context, "half-close response" );
        } );
        using var host = CreateHost ( handler, out int port );
        using var client = await ConnectAndSendAsync ( port );

        try {
            CancellationToken token = await entered.Task.WaitAsync ( IoTimeout );
            NetworkStream stream = client.GetStream ();
            client.Client.Shutdown ( SocketShutdown.Send );
            await Task.Delay ( 250 );
            Assert.IsFalse ( token.IsCancellationRequested, "A send half-close must not cancel the response." );
            release.TrySetResult ( true );
            string response = await ReadUntilClosedAsync ( stream );
            StringAssert.Contains ( response, "HTTP/1.1 200 OK" );
            StringAssert.EndsWith ( response, "\r\n\r\nhalf-close response" );
        }
        finally {
            release.TrySetResult ( true );
        }
    }

    [TestMethod]
    public async Task ThrowingDisconnectCallback_DoesNotSkipDisconnectedEvent () {
        var handler = new TestHandler ( async context => {
            context.Client.DisconnectToken.Register ( () => throw new InvalidOperationException ( "callback failure" ) );
            await WriteResponseAsync ( context, "done" );
        } );
        using var host = CreateHost ( handler, out int port );
        using var client = await ConnectAndSendAsync ( port );

        string response = await ReadUntilClosedAsync ( client.GetStream () );
        StringAssert.EndsWith ( response, "\r\n\r\ndone" );
        Assert.IsTrue ( await handler.Disconnected.Task.WaitAsync ( IoTimeout ) );
    }

    [TestMethod]
    public async Task PreCanceledInlineResponse_CanRetryWithoutSendingCanceledBytes () {
        using var cancellation = new CancellationTokenSource ();
        cancellation.Cancel ();
        var observed = new TaskCompletionSource<OperationCanceledException?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new TestHandler ( async context => {
            context.Response.Headers.Set ( new HttpHeader ( "Content-Length", "3" ) );
            try {
                await context.Response.WriteInlineContentAsync ( Encoding.ASCII.GetBytes ( "old" ), cancellation.Token );
                observed.TrySetResult ( null );
            }
            catch (OperationCanceledException exception) {
                observed.TrySetResult ( exception );
                await context.Response.WriteInlineContentAsync ( Encoding.ASCII.GetBytes ( "new" ) );
            }
        } );
        using var host = CreateHost ( handler, out int port );
        using var client = await ConnectAndSendAsync ( port );

        OperationCanceledException? exception = await observed.Task.WaitAsync ( IoTimeout );
        Assert.IsNotNull ( exception, "The pre-canceled write should throw." );
        Assert.AreEqual ( cancellation.Token, exception.CancellationToken );
        string response = await ReadUntilClosedAsync ( client.GetStream () );
        StringAssert.EndsWith ( response, "\r\n\r\nnew" );
        Assert.IsFalse ( response.Contains ( "old", StringComparison.Ordinal ) );
        Assert.AreEqual ( 1, response.Split ( "HTTP/1.1 200 OK", StringSplitOptions.None ).Length - 1 );
    }

    private static HttpHost CreateHost ( HttpHostHandler handler, out int port ) {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        port = ((IPEndPoint) listener.LocalEndpoint).Port;
        listener.Stop ();

        var host = new HttpHost ( new IPEndPoint ( IPAddress.Loopback, port ) ) { Handler = handler };
        host.Start ();
        return host;
    }

    private static async Task<TcpClient> ConnectAndSendAsync ( int port, string method = "GET", string framing = "", string body = "" ) {
        var client = new TcpClient ();
        using var timeout = new CancellationTokenSource ( IoTimeout );
        try {
            await client.ConnectAsync ( IPAddress.Loopback, port, timeout.Token );
            await client.GetStream ().WriteAsync ( Encoding.ASCII.GetBytes (
                $"{method} / HTTP/1.1\r\nHost: localhost:{port}\r\n{framing}Connection: close\r\n\r\n{body}" ), timeout.Token );
            return client;
        }
        catch {
            client.Dispose ();
            throw;
        }
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream ) {
        using var timeout = new CancellationTokenSource ( IoTimeout );
        using var response = new MemoryStream ();
        await stream.CopyToAsync ( response, timeout.Token );
        return Encoding.ASCII.GetString ( response.ToArray () );
    }

    private static async Task WriteResponseAsync ( HttpHostContext context, string body ) {
        byte [] bytes = Encoding.ASCII.GetBytes ( body );
        context.Response.Headers.Set ( new HttpHeader ( "Content-Length", bytes.Length.ToString () ) );
        await context.Response.WriteInlineContentAsync ( bytes );
    }

    private sealed class TestHandler ( Func<HttpHostContext, Task> onContext ) : HttpHostHandler {
        public TaskCompletionSource<bool> Disconnected { get; } = new ( TaskCreationOptions.RunContinuationsAsynchronously );

        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) => onContext ( context );

        public override Task OnClientDisconnectedAsync ( HttpHost host, HttpHostClient client ) {
            Disconnected.TrySetResult ( true );
            return Task.CompletedTask;
        }
    }
}
