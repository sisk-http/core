// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpChunkedReadStream2.cs
// Repository:  https://github.com/sisk-http/core

using System.Buffers;
using System.Runtime.CompilerServices;

namespace Sisk.Cadente.Streams;

sealed class HttpChunkedReadStream2 : EndableStream {
    private readonly Stream _s;
    private byte [] _buffer;

    private enum MetadataKind {
        Size,
        Terminator,
        Trailer
    }

    private MetadataKind metadataKind;
    private int metadataLength;
    private int remaining;

    private static readonly sbyte [] _hexLookup = new sbyte [ 256 ];

    static HttpChunkedReadStream2 () {
        Array.Fill ( _hexLookup, (sbyte) -1 );
        for (byte c = (byte) '0'; c <= (byte) '9'; c++)
            _hexLookup [ c ] = (sbyte) (c - '0');
        for (byte c = (byte) 'a'; c <= (byte) 'f'; c++)
            _hexLookup [ c ] = (sbyte) (c - 'a' + 10);
        for (byte c = (byte) 'A'; c <= (byte) 'F'; c++)
            _hexLookup [ c ] = (sbyte) (c - 'A' + 10);
    }

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    private static int ParseHexSize ( ReadOnlySpan<byte> buffer ) {
        long result = 0;
        bool hasDigit = false;

        for (int i = 0; i < buffer.Length; i++) {
            byte b = buffer [ i ];
            if (b == (byte) ';' || b == (byte) '\r' || b == (byte) '\n')
                break;

            sbyte digit = _hexLookup [ b ];
            if (digit < 0)
                throw new ChunkParseException ( SR.HttpChunkedReadStream_MalformedChunkSize );

            hasDigit = true;
            result = (result << 4) | (byte) digit;
            if (result > int.MaxValue)
                throw new ChunkParseException ( SR.HttpChunkedReadStream_ChunkSizeTooLarge );
        }

        if (!hasDigit)
            throw new ChunkParseException ( SR.HttpChunkedReadStream_EmptyChunkSize );

        return (int) result;
    }

    public HttpChunkedReadStream2 ( Stream s ) {
        _s = s;
        _buffer = ArrayPool<byte>.Shared.Rent ( 8192 );
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotImplementedException ();

    public override long Position { get => throw new NotImplementedException (); set => throw new NotImplementedException (); }

    public override void Flush () {
        throw new NotImplementedException ();
    }

    public override int Read ( byte [] buffer, int offset, int count ) {
        if (count == 0)
            return 0;

        while (remaining == 0 && !IsEnded) {
            ConsumeMetadata ( _s.Read ( _buffer, metadataLength, MetadataReadLength ) );
        }

        if (IsEnded)
            return 0;

        int read = _s.Read ( buffer, offset, Math.Min ( count, remaining ) );
        remaining -= read;
        return read;
    }

    public override async ValueTask<int> ReadAsync ( Memory<byte> buffer, CancellationToken cancellationToken = default ) {
        cancellationToken.ThrowIfCancellationRequested ();
        if (buffer.IsEmpty)
            return 0;

        while (remaining == 0 && !IsEnded) {
            Memory<byte> metadata = _buffer.AsMemory ( metadataLength, MetadataReadLength );
            int count = await _s.ReadAsync ( metadata, cancellationToken ).ConfigureAwait ( false );
            ConsumeMetadata ( count );
        }

        if (IsEnded)
            return 0;

        // 2026-12-15: Return payload before waiting for CRLF so cancellation cannot hide bytes already read.
        int length = Math.Min ( buffer.Length, remaining );
        int read = await _s.ReadAsync ( buffer [ ..length ], cancellationToken ).ConfigureAwait ( false );
        remaining -= read;
        return read;
    }

    private int MetadataReadLength => metadataKind == MetadataKind.Terminator ? 2 - metadataLength : 1;

    private void ConsumeMetadata ( int count ) {
        if (count == 0) {
            throw new ChunkParseException ( metadataKind == MetadataKind.Terminator
                ? SR.HttpChunkedReadStream_IncompleteChunkTerminator
                : SR.HttpChunkedReadStream_IncompleteChunkMetadata );
        }

        metadataLength += count;
        if (metadataKind == MetadataKind.Terminator) {
            if (metadataLength < 2)
                return;
            if (_buffer [ 0 ] != '\r' || _buffer [ 1 ] != '\n')
                throw new ChunkParseException ( SR.HttpChunkedReadStream_ExpectedCrlfAfterChunkData );

            metadataLength = 0;
            metadataKind = MetadataKind.Size;
            return;
        }

        if (_buffer [ metadataLength - 1 ] != '\n') {
            if (metadataLength >= _buffer.Length)
                throw new ChunkParseException ( SR.HttpChunkedReadStream_ChunkMetadataTooLong );
            return;
        }
        if (metadataLength < 2 || _buffer [ metadataLength - 2 ] != '\r')
            throw new ChunkParseException ( SR.HttpChunkedReadStream_ExpectedCrlf );

        int lineLength = metadataLength - 2;
        if (metadataKind == MetadataKind.Size) {
            remaining = ParseHexSize ( _buffer.AsSpan ( 0, lineLength ) );
            metadataKind = remaining == 0 ? MetadataKind.Trailer : MetadataKind.Terminator;
        }
        else if (lineLength == 0) {
            FinishReading ();
        }
        metadataLength = 0;
    }

    public override long Seek ( long offset, SeekOrigin origin ) {
        throw new NotImplementedException ();
    }

    public override void SetLength ( long value ) {
        throw new NotImplementedException ();
    }

    public override void Write ( byte [] buffer, int offset, int count ) {
        throw new NotImplementedException ();
    }

    protected override void Dispose ( bool disposing ) {
        if (disposing && _buffer.Length > 0) {
            ArrayPool<byte>.Shared.Return ( _buffer );
            _buffer = Array.Empty<byte> ();
        }

        base.Dispose ( disposing );
    }
}
