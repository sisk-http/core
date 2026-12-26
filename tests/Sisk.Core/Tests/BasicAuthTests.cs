// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   BasicAuthTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Text;
using Sisk.BasicAuth;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

[TestClass]
public sealed class BasicAuthTests {

    private static string BasicToken ( string userPass ) {
        return Convert.ToBase64String ( Encoding.UTF8.GetBytes ( userPass ) );
    }

    private static (HttpServerHostContext Host, Func<BasicAuthenticationCredentials?> CapturedCredentials) StartProtectedHost (
        bool cadente, string expectedUserId, string expectedPassword ) {

        var gate = new object ();
        BasicAuthenticationCredentials? captured = null;

        // The explicit Func type disambiguates the sync and async handler constructors.
        Func<BasicAuthenticationCredentials, HttpContext, HttpResponse?> validate =
            ( credentials, _ ) => {
                lock (gate) {
                    captured = credentials;
                }

                return credentials.UserId == expectedUserId && credentials.Password == expectedPassword
                    ? null
                    : new HttpResponse ( HttpStatusCode.Unauthorized ) {
                        Headers = new () { WWWAuthenticate = "Basic realm=\"test-realm\"" }
                    };
            };

        var handler = new BasicAuthenticateRequestHandler ( validate, realmMessage: "test-realm" );

        var host = TestHost.Start (
            r => {
                r.GlobalRequestHandlers = [ handler ];
                r.MapGet ( "/protected", ( HttpRequest req ) => new HttpResponse ( "secret" ) );
            },
            config => {
                config.ErrorsLogsStream = null;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );

        return (host, () => {
            lock (gate) {
                return captured;
            }
        });
    }

    private static async Task<HttpResponseMessage> SendGet ( HttpClient client, string? authorization ) {
        var request = new HttpRequestMessage ( HttpMethod.Get, "protected" );
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation ( "Authorization", authorization );

        return await client.SendAsync ( request );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ValidBase64CredentialsReturnOk ( bool cadente ) {
        var (host, captured) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, $"Basic {BasicToken ( "user:pass" )}" );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "secret", await response.Content.ReadAsStringAsync () );
        Assert.AreEqual ( "user", captured ()?.UserId );
        Assert.AreEqual ( "pass", captured ()?.Password );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task LowercaseSchemeReturnsOk ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, $"basic {BasicToken ( "user:pass" )}" );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "secret", await response.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task PasswordWithColonIsPreserved ( bool cadente ) {
        var (host, captured) = StartProtectedHost ( cadente, "user", "pass:word" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, $"Basic {BasicToken ( "user:pass:word" )}" );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "user", captured ()?.UserId );
        Assert.AreEqual ( "pass:word", captured ()?.Password );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task WrongCredentialsReturnUnauthorized ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, $"Basic {BasicToken ( "user:wrong" )}" );

        Assert.AreEqual ( HttpStatusCode.Unauthorized, response.StatusCode );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task InvalidBase64ReturnsBadRequest ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, "Basic !!!not-base64!!!" );

        Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task PlaintextCredentialsReturnBadRequest ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, "Basic user:pass" );

        Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task MissingAuthorizationReturnsUnauthorizedChallenge ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, null );

        Assert.AreEqual ( HttpStatusCode.Unauthorized, response.StatusCode );
        StringAssert.Contains ( response.Headers.WwwAuthenticate.ToString (), "Basic realm=\"test-realm\"" );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task BearerSchemeReturnsBadRequest ( bool cadente ) {
        var (host, _) = StartProtectedHost ( cadente, "user", "pass" );
        using var _host = host;
        using var client = TestHost.CreateClient ( host );

        var response = await SendGet ( client, $"Bearer {BasicToken ( "user:pass" )}" );

        Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode );
    }
}
