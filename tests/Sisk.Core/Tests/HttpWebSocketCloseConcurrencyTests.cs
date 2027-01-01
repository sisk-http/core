// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpWebSocketCloseConcurrencyTests.cs
// Repository:  https://github.com/sisk-http/core

using System.IO;
using Sisk.Cadente;

namespace tests.Tests;

/// <summary>
/// Regression test for SISK-WS-CLOSE-DISPOSE-CONCURRENCY-001 (Cadente): disposing the
/// <see cref="System.Net.WebSockets.WebSocket"/> created over the 101 upgrade stream must
/// close the underlying connection so a <c>SendAsync</c>/<c>CloseOutputAsync</c> blocked on
/// backpressure is released instead of hanging until the client drains.
/// </summary>
[TestClass]
public sealed class HttpWebSocketCloseConcurrencyTests {

    [TestMethod]
    public void CadenteUpgradeStream_DisposeClosesBaseStream_OnlyWhenFlagged () {
        // 2027-01-01: UndisposableNetworkStream is internal to Sisk.Cadente (visible only to
        // Sisk.Cadente.CoreEngine), so exercise it via reflection. The upgrade stream must close
        // its base stream on dispose; a normal response stream must not (keep-alive).
        Type streamType = typeof ( HttpHost ).Assembly.GetType ( "Sisk.Cadente.Streams.UndisposableNetworkStream" )!;
        Assert.IsNotNull ( streamType );

        var closingBase = new TrackingStream ();
        Stream closing = CreateUndisposableStream ( streamType, closingBase, closeBaseStreamOnDispose: true );
        closing.Dispose ();
        Assert.IsTrue ( closingBase.DisposeCount >= 1, "The upgrade stream must close its base stream on dispose." );

        var keepingBase = new TrackingStream ();
        Stream keeping = CreateUndisposableStream ( streamType, keepingBase, closeBaseStreamOnDispose: false );
        keeping.Dispose ();
        Assert.AreEqual ( 0, keepingBase.DisposeCount, "A normal response stream must keep the base stream open." );
    }

    private static Stream CreateUndisposableStream ( Type streamType, Stream baseStream, bool closeBaseStreamOnDispose ) {
        var constructor = streamType.GetConstructor ( [ typeof ( Stream ), typeof ( bool ) ] );
        Assert.IsNotNull ( constructor, "UndisposableNetworkStream must offer the closeBaseStreamOnDispose constructor." );
        return (Stream) constructor!.Invoke ( [ baseStream, closeBaseStreamOnDispose ] );
    }

    private sealed class TrackingStream : Stream {
        public int DisposeCount { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }

        public override void Flush () { }
        public override int Read ( byte [] buffer, int offset, int count ) => 0;
        public override long Seek ( long offset, SeekOrigin origin ) => 0;
        public override void SetLength ( long value ) { }
        public override void Write ( byte [] buffer, int offset, int count ) { }

        protected override void Dispose ( bool disposing ) {
            if (disposing)
                DisposeCount++;
            base.Dispose ( disposing );
        }
    }
}
