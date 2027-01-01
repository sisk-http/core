// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpChunkedWriteStream.cs
// Repository:  https://github.com/sisk-http/core

using System.Text;

namespace Sisk.Cadente.Streams;

internal class HttpChunkedWriteStream : Stream {
    private Stream _stream;
    private bool _disposed;

    private static readonly byte [] s_crlfBytes = "\r\n"u8.ToArray ();
    private static readonly byte [] s_finalChunkBytes = "0\r\n\r\n"u8.ToArray ();

    public override bool CanRead => false;

    public override bool CanSeek => false;

    // 2026-12-31: CanWrite reflects disposal so callers do not treat the terminated
    // chunked stream as writable after Complete/Dispose (SISK-CHUNKED-WRITE-DISPOSE-001).
    public override bool CanWrite => !_disposed;

    public override long Length => throw new NotImplementedException ();

    public override long Position { get => throw new NotImplementedException (); set => throw new NotImplementedException (); }

    public HttpChunkedWriteStream ( Stream stream ) {
        _stream = stream;
    }

    public override void Flush () {
        ObjectDisposedException.ThrowIf ( _disposed, this );
        _stream.Flush ();
    }

    public override int Read ( byte [] buffer, int offset, int count ) {
        throw new NotImplementedException ();
    }

    public override long Seek ( long offset, SeekOrigin origin ) {
        throw new NotImplementedException ();
    }

    public override void SetLength ( long value ) {
        throw new NotImplementedException ();
    }

    public override void Write ( byte [] buffer, int offset, int count ) {
        ObjectDisposedException.ThrowIf ( _disposed, this );

        // 2026-12-31: validate the buffer and range before writing any byte; the chunk
        // header must not reach the wire when the payload cannot be written, otherwise
        // the chunked framing is corrupted (SISK-CHUNKED-WRITE-ARGS-001).
        ArgumentNullException.ThrowIfNull ( buffer );
        ReadOnlySpan<byte> payload = buffer.AsSpan ( offset, count );

        if (count == 0) {
            return;
        }

        _stream.Write ( Encoding.ASCII.GetBytes ( count.ToString ( "X" ) ) );
        _stream.Write ( s_crlfBytes );
        _stream.Write ( payload );
        _stream.Write ( s_crlfBytes );
    }

    internal void Complete ( bool flush ) {
        if (_disposed) {
            return;
        }
        _disposed = true;

        if (_stream is not { } stream) {
            return;
        }
        _stream = null!;

        stream.Write ( s_finalChunkBytes );
        if (flush) {
            stream.Flush ();
        }
    }

    protected override void Dispose ( bool disposing ) {
        if (disposing) {
            try {
                Complete ( flush: true );
            }
            catch {
                ; // already disposed or closed
            }
        }

        base.Dispose ( disposing );
    }
}
