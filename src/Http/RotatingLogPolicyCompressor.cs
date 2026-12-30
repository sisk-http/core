// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   RotatingLogPolicyCompressor.cs
// Repository:  https://github.com/sisk-http/core

namespace Sisk.Core.Http;

/// <summary>
/// Provides a base class for implementing log compression policies.
/// </summary>
public abstract class RotatingLogPolicyCompressor {

    /// <summary>
    /// Keeps the most recent whole lines that fit within <see cref="RotatingLogPolicy.MaximumSize"/> without creating an archive.
    /// If the newest line alone exceeds the limit, the log is cleared.
    /// </summary>
    public static readonly RotatingLogPolicyCompressor Null = new NullRotatingLogPolicyCompressor ();

    /// <summary>
    /// Gets the compressed file name based on the provided pre-formatted name.
    /// </summary>
    /// <param name="preFormattedName">The pre-formatted name of the log file.</param>
    /// <returns>The compressed file name, or <see langword="null"/> to remove the oldest lines from the base log without creating an archive.</returns>
    public abstract string? GetCompressedFileName ( string preFormattedName );

    /// <summary>
    /// Gets a stream for compressing the log file.
    /// </summary>
    /// <param name="logFileStream">The stream of the log file to be compressed.</param>
    /// <returns>A stream for compressing the log file.</returns>
    public abstract Stream GetCompressingStream ( Stream logFileStream );

    private sealed class NullRotatingLogPolicyCompressor : RotatingLogPolicyCompressor {
        public override string? GetCompressedFileName ( string preFormattedName ) => null;

        public override Stream GetCompressingStream ( Stream logFileStream ) => Stream.Null;
    }
}