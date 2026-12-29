// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of this publication, available at
//
// File name:   HttpContextAmbientScopeTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Sisk.Cadente;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;

namespace tests.Tests;

[TestClass]
public sealed class HttpContextAmbientScopeTests {

    [TestMethod]
    public async Task HandleContext_RestoresPreviousAmbientContext_AfterRequestCompletes () {
        int port;
        using (var listener = new TcpListener ( IPAddress.Loopback, 0 )) {
            listener.Start ();
            port = ((IPEndPoint) listener.LocalEndpoint).Port;
        }

        var observations = Channel.CreateUnbounded<AmbientObservation> ();

        HttpHostHandler? innerHandler = null;
        var engine = new CadenteHttpServerEngine ( host => {
            innerHandler = host.Handler;
            host.Handler = new AmbientScopeCapturingHandler ( innerHandler!, observations.Writer );
        } );

        using var server = HttpServer.CreateBuilder ()
            .UseEngine ( engine )
            .UseListeningPort ( $"http://127.0.0.1:{port}/" )
            .UseConfiguration ( configuration => {
                configuration.ThrowExceptions = false;
                configuration.AccessLogsStream = null;
                configuration.ErrorsLogsStream = null;
            } )
            .UseRouter ( router => {
                router.MapGet ( "/whoami", _ => {
                    HttpContext? context = HttpContext.GetCurrentContext ();
                    string? marker = context?.Request.Headers [ "X-Marker" ];
                    return new HttpResponse ( marker ?? "missing" );
                } );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds ( 5 ) };

        string [] markers = [ "alpha-1", "bravo-2", "charlie-3" ];
        foreach (string marker in markers) {
            using var request = new HttpRequestMessage ( HttpMethod.Get, $"http://127.0.0.1:{port}/whoami" );
            request.Headers.Add ( "X-Marker", marker );

            using HttpResponseMessage response = await client.SendAsync ( request );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
            Assert.AreEqual ( marker, await response.Content.ReadAsStringAsync () );

            AmbientObservation observation = await observations.Reader.ReadAsync ().AsTask ().WaitAsync ( TimeSpan.FromSeconds ( 5 ) );

            Assert.IsFalse ( observation.BeforeIsRequestContext, "No ambient HttpContext should exist before the inner handler runs." );
            Assert.IsNull ( observation.BeforeContext, "GetCurrentContext() should return null before the inner handler runs." );

            Assert.IsFalse ( observation.AfterIsRequestContext, "HttpContext leaked after HandleContext returned: IsRequestContext is still true." );
            Assert.IsNull ( observation.AfterContext, "HttpContext leaked after HandleContext returned: GetCurrentContext() still returns the finished request context." );
            Assert.IsTrue ( observation.AfterCurrentThrowsInvalidOperation, "HttpContext.Current should throw InvalidOperationException after HandleContext returned." );
        }

        Assert.IsFalse ( observations.Reader.TryRead ( out _ ), "Unexpected extra ambient-context observation." );
    }

    public sealed record AmbientObservation (
        bool BeforeIsRequestContext,
        HttpContext? BeforeContext,
        bool AfterIsRequestContext,
        HttpContext? AfterContext,
        bool AfterCurrentThrowsInvalidOperation
    );

    private sealed class AmbientScopeCapturingHandler : HttpHostHandler {
        private readonly HttpHostHandler innerHandler;
        private readonly ChannelWriter<AmbientObservation> observationWriter;

        public AmbientScopeCapturingHandler ( HttpHostHandler innerHandler, ChannelWriter<AmbientObservation> observationWriter ) {
            this.innerHandler = innerHandler;
            this.observationWriter = observationWriter;
        }

        public override async Task OnContextCreatedAsync ( HttpHost host, HttpHostContext context ) {
            bool beforeIsRequestContext = HttpContext.IsRequestContext;
            HttpContext? beforeContext = HttpContext.GetCurrentContext ();

            await innerHandler.OnContextCreatedAsync ( host, context );

            bool afterIsRequestContext = HttpContext.IsRequestContext;
            HttpContext? afterContext = HttpContext.GetCurrentContext ();

            bool afterCurrentThrowsInvalidOperation = false;
            try {
                _ = HttpContext.Current;
            }
            catch (InvalidOperationException) {
                afterCurrentThrowsInvalidOperation = true;
            }

            observationWriter.TryWrite ( new AmbientObservation (
                beforeIsRequestContext,
                beforeContext,
                afterIsRequestContext,
                afterContext,
                afterCurrentThrowsInvalidOperation
            ) );
        }
    }
}
