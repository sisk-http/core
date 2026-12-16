// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   EndableStream.cs
// Repository:  https://github.com/sisk-http/core

using System.Buffers;

namespace Sisk.Cadente.Streams;

abstract class EndableStream : Stream {
    volatile bool _ended = false;

    public bool IsEnded => _ended;
    internal HttpHostClient? Client { get; set; }

    protected void FinishReading () {
        _ended = true;
        if (Client is { ObservationRequested: true } client)
            client.ActiveConnection?.ObserveReset ();
    }

    public sealed override Task<int> ReadAsync ( byte [] buffer, int offset, int count, CancellationToken cancellationToken ) {
        return ReadAsync ( buffer.AsMemory ( offset, count ), cancellationToken ).AsTask ();
    }

    public abstract override ValueTask<int> ReadAsync ( Memory<byte> buffer, CancellationToken cancellationToken = default );

    public async Task<bool> DrainAsync ( CancellationToken cancellation ) {

        byte [] discardBuffer = ArrayPool<byte>.Shared.Rent ( 8192 );
        try {
            while (!cancellation.IsCancellationRequested) {
                if (IsEnded) {
                    return true;
                }

                int read = await ReadAsync ( discardBuffer.AsMemory (), cancellation ).ConfigureAwait ( false );
                if (read == 0) {
                    return true;
                }
            }
            return false;
        }
        catch (OperationCanceledException) {
            return false;
        }
        finally {
            ArrayPool<byte>.Shared.Return ( discardBuffer );
        }
    }
}