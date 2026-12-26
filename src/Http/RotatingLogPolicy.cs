// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   RotatingLogPolicy.cs
// Repository:  https://github.com/sisk-http/core

using System.Buffers;
using System.Text;
using System.Timers;

namespace Sisk.Core.Http {
    /// <summary>
    /// Provides a managed utility for rotating log files by their file size.
    /// </summary>
    public sealed class RotatingLogPolicy : IDisposable {
        private System.Timers.Timer? checkTimer;
        internal LogStream? _logStream;
        private bool disposedValue;

        /// <summary>
        /// Gets the file size threshold in bytes above which the log is rotated.
        /// </summary>
        public long MaximumSize { get; private set; }

        /// <summary>
        /// Gets the time interval between checks.
        /// </summary>
        public TimeSpan Due { get; private set; }

        /// <summary>
        /// Gets or sets the compressor used to compress the log files.
        /// </summary>
        public RotatingLogPolicyCompressor Compressor { get; set; } = new GZipRotatingLogPolicyCompressor ();

        /// <summary>
        /// Creates an new <see cref="RotatingLogPolicy"/> instance with the given <see cref="LogStream"/> object to watch.
        /// </summary>
        public RotatingLogPolicy ( LogStream ls ) {
            if (ls.rotatingLogPolicy != null) {
                throw new InvalidOperationException ( SR.LogStream_RotatingLogPolicy_AlreadyBind );
            }
            _logStream = ls;
            _logStream.rotatingLogPolicy = this;
        }

        /// <summary>
        /// Defines the time interval and size threshold for starting the task, and then starts the task.
        /// </summary>
        /// <remarks>
        /// The first run is performed immediately after calling this method.
        /// </remarks>
        /// <param name="maximumSize">The non-negative size threshold of the log file size in byte count.</param>
        /// <param name="due">The time interval between checks.</param>
        /// <param name="compressor">The compressor to use, or <see langword="null"/> for GZip. Use <see cref="RotatingLogPolicyCompressor.Null"/> to trim the log without archiving it.</param>
        public void Configure ( long maximumSize, TimeSpan due, RotatingLogPolicyCompressor? compressor = null ) {
            if (checkTimer?.Enabled == true) {
                return;
            }
            if (string.IsNullOrEmpty ( _logStream?.FilePath )) {
                throw new NotSupportedException ( SR.LogStream_RotatingLogPolicy_NotLocalFile );
            }
            if (due == TimeSpan.Zero) {
                throw new ArgumentException ( SR.LogStream_RotatingLogPolicy_IntervalZero );
            }

            MaximumSize = maximumSize;
            Due = due;
            Compressor = compressor ?? new GZipRotatingLogPolicyCompressor ();

            checkTimer ??= new System.Timers.Timer () {
                AutoReset = false
            };

            checkTimer.Interval = Due.TotalMilliseconds;
            checkTimer.Elapsed += Check;
            checkTimer.Start ();
        }

        private void Check ( object? state, ElapsedEventArgs e ) {
            if (disposedValue)
                return;
            if (_logStream is not { Disposed: false } logStream)
                return;
            if (checkTimer is null)
                return;

            string file = logStream.FilePath!;

            if (File.Exists ( file )) {
                FileInfo fileInfo = new FileInfo ( file );

                if (fileInfo.Length > MaximumSize) {

                    DateTime now = DateTime.Now;

                    string ext = fileInfo.Extension;
                    string safeDatetime = $"{now.Day:D2}-{now.Month:D2}-{now.Year}T{now.Hour:D2}-{now.Minute:D2}-{now.Second:D2}.{now.Millisecond:D4}";
                    string preFormattedFileName = $"{fileInfo.FullName}.{safeDatetime}{ext}";

                    try {
                        string? finalFileName = Compressor.GetCompressedFileName ( preFormattedFileName );
                        RotateFile ( logStream, fileInfo, finalFileName );
                    }
                    catch (Exception ex) {
                        // 2026-12-19: The queue consumer needs the rotation lock to make room for this error.
                        logStream.WriteException ( ex, SR.Format ( SR.LogStream_RotatingLogPolicy_CompressException, fileInfo.FullName ) );
                    }
                }
            }

            checkTimer.Interval = Due.TotalMilliseconds;
            checkTimer.Start ();
        }

        private void RotateFile ( LogStream logStream, FileInfo fileInfo, string? finalFileName ) {
            logStream.rotatingPolicyLocker.Wait ();
            try {
                using FileStream baseLogStream = fileInfo.Open ( FileMode.OpenOrCreate );
                if (finalFileName is null) {
                    TrimOldestLines ( baseLogStream, logStream.Encoding );
                    return;
                }

                using FileStream compressedFileStream = new FileInfo ( finalFileName ).Create ();
                using Stream compressingStream = Compressor.GetCompressingStream ( compressedFileStream );
                baseLogStream.CopyTo ( compressingStream );
                baseLogStream.SetLength ( 0 );
            }
            finally {
                logStream.rotatingPolicyLocker.Release ();
            }
        }

        private void TrimOldestLines ( FileStream file, Encoding encoding ) {
            long length = file.Length;
            if (length <= MaximumSize) {
                return;
            }

            using var owner = MemoryPool<byte>.Shared.Rent ( 64 * 1024 );
            Span<byte> buffer = owner.Memory.Span;
            int preambleLength = 0;
            if (!encoding.Preamble.IsEmpty && length >= encoding.Preamble.Length) {
                Span<byte> header = buffer [ ..encoding.Preamble.Length ];
                file.ReadExactly ( header );
                if (header.SequenceEqual ( encoding.Preamble )) {
                    preambleLength = header.Length;
                }
            }

            long available = MaximumSize - preambleLength;
            if (available <= 0) {
                file.SetLength ( 0 );
                return;
            }

            byte [] lineFeed = encoding.GetBytes ( "\n" );
            long source = FindLineStart ( file, length - available, lineFeed, buffer );
            if (source == length) {
                file.SetLength ( 0 );
                return;
            }

            long destination = preambleLength;
            while (source < length) {
                int count = (int) Math.Min ( buffer.Length, length - source );
                file.Position = source;
                file.ReadExactly ( buffer [ ..count ] );
                file.Position = destination;
                file.Write ( buffer [ ..count ] );
                source += count;
                destination += count;
            }

            file.SetLength ( destination );
        }

        private static long FindLineStart ( FileStream file, long minimumStart, ReadOnlySpan<byte> lineFeed, Span<byte> buffer ) {
            // 2026-12-19: Include the preceding code unit so an exact fit keeps the first line, even in UTF-16/32.
            long offset = minimumStart - 1;
            file.Position = offset - offset % lineFeed.Length;
            long length = file.Length;
            while (file.Position < length) {
                int count = (int) Math.Min ( buffer.Length, length - file.Position );
                file.ReadExactly ( buffer [ ..count ] );
                for (int i = 0; i <= count - lineFeed.Length; i += lineFeed.Length) {
                    if (buffer.Slice ( i, lineFeed.Length ).SequenceEqual ( lineFeed )) {
                        return file.Position - count + i + lineFeed.Length;
                    }
                }
            }

            return length;
        }

        private void Dispose ( bool disposing ) {
            if (!disposedValue) {
                if (disposing) {
                    checkTimer?.Dispose ();
                    _logStream?.Dispose ();
                }

                _logStream = null;
                disposedValue = true;
            }
        }

        /// <inheritdoc/>
        public void Dispose () {
            Dispose ( disposing: true );
            GC.SuppressFinalize ( this );
        }
    }
}
