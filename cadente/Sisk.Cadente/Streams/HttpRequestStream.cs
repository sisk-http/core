// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpRequestStream.cs
// Repository:  https://github.com/sisk-http/core

using Sisk.Cadente.HttpSerializer;

namespace Sisk.Cadente.Streams;

internal sealed class HttpRequestStream : EndableStream {
    private readonly Stream s;
    private readonly HttpRequestBase baseRequest;
    private long read;
    private int bufferPosition;

    internal int ConsumedBufferedBytes => bufferPosition;

    public HttpRequestStream ( Stream clientStream, HttpRequestBase baseRequest ) {
        s = clientStream;
        this.baseRequest = baseRequest;
    }

    public override bool CanRead => s.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => baseRequest.ContentLength;

    public override long Position { get => read; set => s.Position = value; }

    public override void Flush () {
        s.Flush ();
    }

    public override int Read ( byte [] buffer, int offset, int count ) {
        int length = GetReadLength ( count );
        if (length == 0)
            return 0;

        int buffered = ReadFromBuffer ( buffer.AsSpan ( offset, length ) );
        return CompleteRead ( buffered > 0 ? buffered : s.Read ( buffer, offset, length ) );
    }

    public override async ValueTask<int> ReadAsync ( Memory<byte> buffer, CancellationToken cancellationToken = default ) {
        cancellationToken.ThrowIfCancellationRequested ();
        int length = GetReadLength ( buffer.Length );
        if (length == 0)
            return 0;

        buffer = buffer [ ..length ];
        int buffered = ReadFromBuffer ( buffer.Span );
        if (buffered > 0)
            return CompleteRead ( buffered );

        int count = await s.ReadAsync ( buffer, cancellationToken ).ConfigureAwait ( false );
        return CompleteRead ( count );
    }

    private int GetReadLength ( int count ) {
        if (baseRequest.ContentLength > 0)
            return (int) Math.Min ( count, baseRequest.ContentLength - read );

        return count;
    }

    private int ReadFromBuffer ( Span<byte> destination ) {
        ReadOnlySpan<byte> available = baseRequest.BufferedContent.Span [ bufferPosition.. ];
        int count = Math.Min ( destination.Length, available.Length );
        available [ ..count ].CopyTo ( destination );
        bufferPosition += count;
        return count;
    }

    private int CompleteRead ( int count ) {
        if (count == 0 && baseRequest.ContentLength > 0)
            throw new EndOfStreamException ( SR.HttpRequestStream_UnexpectedEndOfBody );

        read += count;
        if (baseRequest.ContentLength > 0 && read == baseRequest.ContentLength)
            FinishReading ();

        return count;
    }

    public override long Seek ( long offset, SeekOrigin origin ) {
        return s.Seek ( offset, origin );
    }

    public override void SetLength ( long value ) {
        s.SetLength ( value );
    }

    public override void Write ( byte [] buffer, int offset, int count ) {
        s.Write ( buffer, offset, count );
    }
}
