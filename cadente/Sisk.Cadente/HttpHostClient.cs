// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpHostClient.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace Sisk.Cadente;

/// <summary>
/// Represents an HTTP host client with its endpoint and certificate information.
/// </summary>
public sealed class HttpHostClient {

    /// <summary>
    /// Gets the endpoint of the client.
    /// </summary>
    public IPEndPoint ClientEndpoint { get; }

    /// <summary>
    /// Gets the client certificate, if any.
    /// </summary>
    public X509Certificate? ClientCertificate { get; internal set; }

    /// <summary>
    /// Gets whether the client connection was established over SSL/TLS.
    /// </summary>
    public bool IsSecureConnection { get; internal set; }

    /// <summary>
    /// Gets or sets an optional state object associated with the client.
    /// </summary>
    public object? State { get; set; }

    private readonly CancellationToken disconnectToken;
    internal volatile HttpConnection? ActiveConnection;
    internal volatile bool ObservationRequested;

    /// <summary>
    /// Gets a token shared by requests on this connection and canceled when Cadente detects a disconnect.
    /// </summary>
    /// <remarks>
    /// Reading this property during a handler also watches for a TCP reset when no request body remains.
    /// A send half-close does not prevent a client from receiving the response. Pending input can delay
    /// detection, so use a separate timeout for work that must be bounded.
    /// </remarks>
    public CancellationToken DisconnectToken {
        get {
            ObservationRequested = true;
            ActiveConnection?.ObserveReset ();
            return disconnectToken;
        }
    }

    internal HttpHostClient ( IPEndPoint clientEndpoint, CancellationToken cancellation ) {
        ClientEndpoint = clientEndpoint;
        disconnectToken = cancellation;
    }
}
