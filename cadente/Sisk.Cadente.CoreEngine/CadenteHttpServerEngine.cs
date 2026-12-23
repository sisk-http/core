
// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   CadenteHttpServerEngine.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Threading.Channels;
using Sisk.Core.Http;
using Sisk.Core.Http.Engine;

namespace Sisk.Cadente.CoreEngine {

    /// <summary>
    /// Represents an HTTP server engine based on the Cadente host.
    /// This class implements <see cref="HttpServerEngine"/> and <see cref="IDisposable"/>
    /// to manage the lifecycle of the HTTP server.
    /// </summary>
    public sealed class CadenteHttpServerEngine : HttpServerEngine, IDisposable {
        private List<HttpHost> hosts = [];
        private List<ListeningHost> prefixes = [];
        private TimeSpan idleConnectionTimeout = TimeSpan.FromSeconds ( 90 );
        private bool isDisposed;
        private HttpServer? server;

        private Action<HttpHost>? setupHostAction;
        private Channel<CadenteHttpServerEngineContext> _pendingContexts = Channel.CreateBounded<CadenteHttpServerEngineContext> ( new BoundedChannelOptions ( capacity: Environment.ProcessorCount * 512 ) {
            AllowSynchronousContinuations = false,
            SingleReader = true,
            SingleWriter = false
        } );

        /// <summary>
        /// Initializes a new instance of the <see cref="CadenteHttpServerEngine"/> class.
        /// </summary>
        public CadenteHttpServerEngine () {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="CadenteHttpServerEngine"/> class
        /// with a specified action to set up each HTTP host.
        /// </summary>
        /// <param name="hostSetupAction">An action that is executed for each <see cref="HttpHost"/> to configure it.</param>
        public CadenteHttpServerEngine ( Action<HttpHost> hostSetupAction ) {
            setupHostAction = hostSetupAction;
        }

        /// <inheritdoc/>
        public override TimeSpan IdleConnectionTimeout {
            get => idleConnectionTimeout;
            set => idleConnectionTimeout = value;
        }

        /// <inheritdoc/>
        public override string [] ListeningPrefixes => prefixes
            .SelectMany ( s => s.SslOptions switch {
                null => s.Ports,
                _ => s.Ports.Select ( p => new ListeningPort ( true, p.Hostname, p.Port, p.Path ) )
            } )
            .Select ( s => s.ToString ( includePath: true ) )
            .ToArray ();

        /// <inheritdoc/>
        public override HttpServerEngineContextEventLoopMecanism EventLoopMecanism => HttpServerEngineContextEventLoopMecanism.EngineManagedContext;

        /// <inheritdoc/>
        public override void SetListeningHosts ( IEnumerable<ListeningHost> hosts ) {
            prefixes = [ .. hosts ];
        }

        HttpHost CreateHost ( ListeningHost lhhost, IPEndPoint endpoint ) {

            var host = new HttpHost ( endpoint );

            if (lhhost.SslOptions is { } sslOptions) {
                host.HttpsOptions = new ( sslOptions.ServerCertificate ) {
                    AllowedProtocols = sslOptions.AllowedProtocols,
                    CheckCertificateRevocation = sslOptions.CheckCertificateRevocation,
                    ClientCertificateRequired = sslOptions.ClientCertificateRequired
                };
            }

            host.TimeoutManager.ClientReadTimeout = idleConnectionTimeout;
            host.TimeoutManager.ClientWriteTimeout = idleConnectionTimeout;

            host.Handler = new CadenteHttpEngineHostHandler ( this );
            setupHostAction?.Invoke ( host );

            return host;
        }

        /// <inheritdoc/>
        public override void OnConfiguring ( HttpServer server, HttpServerConfiguration configuration ) {
            this.server = server;

            foreach (ListeningHost prefix in prefixes) {
                prefix.EnsureReady ();
            }

            foreach (ListeningHost prefix in prefixes) {

                foreach (ListeningPort port in prefix.Ports) {

                    var rawUri = port.ToString ( includePath: false );
                    var uri = new Uri ( rawUri );

                    if (IPAddress.TryParse ( uri.Host, out var ipaddress )) {

                        var host = CreateHost ( prefix, new IPEndPoint ( ipaddress, uri.Port ) );
                        hosts.Add ( host );
                    }
                    else {
                        var dnsHost = Dns.GetHostEntry ( uri.Host );
                        if (dnsHost.AddressList.Length < 1)
                            throw new ArgumentException ( SR.Format ( SR.CadenteHttpServerEngine_DnsResolveFailed, uri.Host ) );

                        foreach (var address in dnsHost.AddressList) {

                            var host = CreateHost ( prefix, new IPEndPoint ( address, uri.Port ) );
                            hosts.Add ( host );
                        }
                    }
                }
            }
        }

        /// <inheritdoc/>
        public override void StartServer () {
            foreach (var host in hosts) {
                host.Start ();
            }
        }

        /// <inheritdoc/>
        public override void StopServer () {
            foreach (var host in hosts) {
                host.Dispose ();
            }
            hosts.Clear ();
        }

        /// <inheritdoc/>
        public override void Dispose () {
            if (isDisposed)
                return;
            StopServer ();
            isDisposed = true;
            GC.SuppressFinalize ( this );
        }

        /// <inheritdoc/>
        public override IAsyncResult BeginGetContext ( AsyncCallback? callback, object? state ) {
            throw new NotImplementedException ();
        }

        /// <inheritdoc/>
        public override HttpServerEngineContext EndGetContext ( IAsyncResult asyncResult ) {
            throw new NotImplementedException ();
        }

        internal void EnqueueContext ( CadenteHttpServerEngineContext context ) {
            if (!_pendingContexts.Writer.TryWrite ( context )) {
                throw new InvalidOperationException ( SR.CadenteHttpServerEngine_FailedToEnqueueContext );
            }
        }

        internal void ProcessContext ( CadenteHttpServerEngineContext context ) {
            if (server is null) {
                throw new InvalidOperationException ( SR.CadenteHttpServerEngine_NotConfigured );
            }

            server.HandleContext ( context );
        }

        /// <inheritdoc/>
        public override async Task<HttpServerEngineContext> GetContextAsync ( CancellationToken cancellationToken = default ) {
            return await _pendingContexts.Reader.ReadAsync ( cancellationToken );
        }
    }
}
