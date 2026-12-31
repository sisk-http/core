// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteChunkedWriteStreamTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente;

namespace tests.Tests;

[TestClass]
public sealed class CadenteChunkedWriteStreamTests {
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds ( 5 );

    [TestMethod]
    public async Task InvalidOffsetCount_ThrowsBeforeWritingChunkHeader () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            stream.Write ( new byte [ 5 ], offset: 2, count: 10 );
            return Task.CompletedTask;
        } );

        Assert.IsInstanceOfType ( observed, typeof ( ArgumentOutOfRangeException ), $"Expected ArgumentOutOfRangeException, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", GetBody ( raw ) );
    }

    [TestMethod]
    public async Task NegativeCount_ThrowsBeforeWritingChunkHeader () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            stream.Write ( new byte [ 5 ], offset: 0, count: -1 );
            return Task.CompletedTask;
        } );

        Assert.IsInstanceOfType ( observed, typeof ( ArgumentOutOfRangeException ), $"Expected ArgumentOutOfRangeException, got {observed?.GetType ().FullName}: {observed?.Message}" );
        string body = GetBody ( raw );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", body );
        Assert.IsFalse ( body.Contains ( "FFFFFFFF", StringComparison.Ordinal ), $"Invalid chunk header reached the wire. Raw response: {raw}" );
    }

    [TestMethod]
    public async Task NullBufferWithCount_ThrowsBeforeWritingChunkHeader () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            stream.Write ( null!, offset: 0, count: 1 );
            return Task.CompletedTask;
        } );

        Assert.IsInstanceOfType ( observed, typeof ( ArgumentNullException ), $"Expected ArgumentNullException, got {observed?.GetType ().FullName}: {observed?.Message}" );
        string body = GetBody ( raw );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", body );
        Assert.IsFalse ( body.Contains ( "\r\n1\r\n", StringComparison.Ordinal ), $"Invalid chunk header reached the wire. Raw response: {raw}" );
    }

    [TestMethod]
    public async Task NullBufferWithZeroCount_ThrowsArgumentNullException () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            stream.Write ( null!, offset: 0, count: 0 );
            return Task.CompletedTask;
        } );

        Assert.IsInstanceOfType ( observed, typeof ( ArgumentNullException ), $"Expected ArgumentNullException, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", GetBody ( raw ) );
    }

    [TestMethod]
    public async Task WriteAndFlushAfterDispose_ThrowObjectDisposedException () {
        Exception? writeAfterDispose = null;
        Exception? flushAfterDispose = null;
        Exception? zeroWriteAfterDispose = null;
        bool canWriteAfterDispose = true;

        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( async stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "ok" ) );
            await stream.DisposeAsync ();

            canWriteAfterDispose = stream.CanWrite;

            try {
                stream.Write ( Encoding.ASCII.GetBytes ( "x" ) );
            }
            catch (Exception ex) {
                writeAfterDispose = ex;
            }

            try {
                stream.Flush ();
            }
            catch (Exception ex) {
                flushAfterDispose = ex;
            }

            try {
                stream.Write ( new byte [ 1 ], offset: 0, count: 0 );
            }
            catch (Exception ex) {
                zeroWriteAfterDispose = ex;
            }

            // A repeated dispose must stay idempotent and must not write a second terminator.
            stream.Dispose ();
        } );

        Assert.IsNull ( observed, $"Scenario should capture its own exceptions, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.IsInstanceOfType ( writeAfterDispose, typeof ( ObjectDisposedException ), $"Expected ObjectDisposedException from Write, got {writeAfterDispose?.GetType ().FullName}: {writeAfterDispose?.Message}" );
        Assert.IsInstanceOfType ( flushAfterDispose, typeof ( ObjectDisposedException ), $"Expected ObjectDisposedException from Flush, got {flushAfterDispose?.GetType ().FullName}: {flushAfterDispose?.Message}" );
        Assert.IsInstanceOfType ( zeroWriteAfterDispose, typeof ( ObjectDisposedException ), $"Expected ObjectDisposedException from zero-count Write, got {zeroWriteAfterDispose?.GetType ().FullName}: {zeroWriteAfterDispose?.Message}" );
        Assert.IsFalse ( canWriteAfterDispose, "CanWrite should be false after disposal." );

        string body = GetBody ( raw );
        Assert.AreEqual ( "2\r\nok\r\n0\r\n\r\n", body );
        Assert.AreEqual ( 1, CountOccurrences ( body, "0\r\n\r\n" ) );
    }

    [TestMethod]
    public async Task ValidWriteAndDispose_WritesSingleTerminator () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( async stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            await stream.DisposeAsync ();
        } );

        Assert.IsNull ( observed, $"Valid chunked write should not throw, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", GetBody ( raw ) );
    }

    [TestMethod]
    public async Task ValidWriteWithOffset_WritesOnlyPayloadSlice () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( async stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "xxhelloyy" ), offset: 2, count: 5 );
            await stream.DisposeAsync ();
        } );

        Assert.IsNull ( observed, $"Valid chunked write should not throw, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", GetBody ( raw ) );
    }

    [TestMethod]
    public async Task ZeroCountWrite_WritesNoChunk () {
        (string raw, Exception? observed) = await RunChunkedScenarioAsync ( async stream => {
            stream.Write ( Encoding.ASCII.GetBytes ( "hello" ) );
            stream.Write ( new byte [ 5 ], offset: 0, count: 0 );
            stream.Write ( Array.Empty<byte> (), offset: 0, count: 0 );
            await stream.DisposeAsync ();
        } );

        Assert.IsNull ( observed, $"Zero-count chunked write should not throw, got {observed?.GetType ().FullName}: {observed?.Message}" );
        Assert.AreEqual ( "5\r\nhello\r\n0\r\n\r\n", GetBody ( raw ) );
    }

    private static async Task<(string Raw, Exception? Observed)> RunChunkedScenarioAsync ( Func<Stream, Task> scenario ) {
        var observed = new TaskCompletionSource<Exception?> ( TaskCreationOptions.RunContinuationsAsynchronously );
        var handler = new DelegateHandler ( async context => {
            await using Stream stream = await context.Response.GetResponseStreamAsync ( chunked: true );
            Exception? exception = null;
            try {
                await scenario ( stream );
            }
            catch (Exception ex) {
                exception = ex;
            }

            observed.TrySetResult ( exception );
        } );
        using var host = CreateHost ( handler, out int port );

        string raw = await SendAndReadAsync ( port );
        Exception? exception = await observed.Task.WaitAsync ( IoTimeout );
        return (raw, exception);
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

    private static async Task<string> SendAndReadAsync ( int port ) {
        using var client = new TcpClient ();
        using var timeout = new CancellationTokenSource ( IoTimeout );
        await client.ConnectAsync ( IPAddress.Loopback, port, timeout.Token );
        NetworkStream stream = client.GetStream ();
        await stream.WriteAsync ( Encoding.ASCII.GetBytes ( $"GET / HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n" ), timeout.Token );
        return await ReadUntilClosedAsync ( stream, timeout.Token );
    }

    private static async Task<string> ReadUntilClosedAsync ( NetworkStream stream, CancellationToken cancellationToken ) {
        using var response = new MemoryStream ();
        try {
            await stream.CopyToAsync ( response, cancellationToken );
        }
        catch (IOException) {
            // An aborted response may reset the connection instead of closing it gracefully.
        }

        return Encoding.ASCII.GetString ( response.ToArray () );
    }

    private static string GetBody ( string rawResponse ) {
        int headerEnd = rawResponse.IndexOf ( "\r\n\r\n", StringComparison.Ordinal );
        Assert.IsTrue ( headerEnd >= 0, $"Raw response is missing the header terminator. Raw response: {rawResponse}" );
        return rawResponse [ (headerEnd + 4).. ];
    }

    private static int CountOccurrences ( string text, string value ) {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf ( value, index, StringComparison.Ordinal )) >= 0) {
            count++;
            index += value.Length;
        }

        return count;
    }

    private sealed class DelegateHandler ( Func<HttpHostContext, Task> onContext ) : HttpHostHandler {
        public override Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            return onContext ( context );
        }
    }
}
