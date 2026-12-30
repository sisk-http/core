// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   BasicAuthTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Reflection;
using System.Text;
using Sisk.BasicAuth;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using tests.TestUtils;

namespace Sisk.Core.Tests {

    [TestClass]
    [DoNotParallelize]
    public sealed class BasicAuthHandlerTests {

        private static string BasicHeader ( string credentials, string scheme = "Basic" ) {
            return $"{scheme} {Convert.ToBase64String ( Encoding.UTF8.GetBytes ( credentials ) )}";
        }

        private static async Task<(HttpStatusCode Status, string Challenge, BasicAuthenticationCredentials? Validated)> SendAsync (
            bool cadente, string? authorization, bool reject = false ) {

            BasicAuthenticationCredentials? validated = null;
            HttpResponse? Validate ( BasicAuthenticationCredentials credentials, HttpContext context ) {
                Volatile.Write ( ref validated, credentials );
                return reject ? new HttpResponse ( HttpStatusCode.Unauthorized ) : null;
            }

            using var host = TestHost.Start (
                router => {
                    router.GlobalRequestHandlers = [ new BasicAuthenticateRequestHandler ( Validate, realmMessage: "test-realm" ) ];
                    router.MapGet ( "/protected", ( HttpRequest request ) => new HttpResponse ( "secret" ) );
                },
                config => {
                    if (cadente)
                        config.Engine = new CadenteHttpServerEngine ();
                } );
            using var client = TestHost.CreateClient ( host );
            using var request = new HttpRequestMessage ( HttpMethod.Get, "protected" );
            if (authorization is not null)
                Assert.IsTrue ( request.Headers.TryAddWithoutValidation ( "Authorization", authorization ) );

            using var response = await client.SendAsync ( request );
            return (response.StatusCode, response.Headers.WwwAuthenticate.ToString (), Volatile.Read ( ref validated ));
        }

        [TestMethod]
        [DataRow ( false, "Basic", "user", "pass" )]
        [DataRow ( true, "Basic", "user", "pass" )]
        [DataRow ( false, "basic", "josé", "café" )]
        [DataRow ( true, "basic", "josé", "café" )]
        [DataRow ( false, "Basic", "user", "pass:word" )]
        [DataRow ( true, "Basic", "user", "pass:word" )]
        public async Task ValidBasicHeaderPassesDecodedCredentialsToValidator ( bool cadente, string scheme, string userId, string password ) {
            var result = await SendAsync ( cadente, BasicHeader ( $"{userId}:{password}", scheme ) );

            Assert.AreEqual ( HttpStatusCode.OK, result.Status );
            Assert.AreEqual ( userId, result.Validated?.UserId );
            Assert.AreEqual ( password, result.Validated?.Password );
        }

        public static IEnumerable<object []> MalformedHeaders () {
            byte [] invalidUtf8 = [ (byte) 'u', (byte) ':', 0xff ];

            foreach (bool cadente in new [] { false, true }) {
                yield return [ cadente, "Basic" ];
                yield return [ cadente, "Basic !!!not-base64!!!" ];
                yield return [ cadente, "Basic user:pass" ];
                yield return [ cadente, BasicHeader ( "user:pass", "Bearer" ) ];
                yield return [ cadente, BasicHeader ( "missing-separator" ) ];
                yield return [ cadente, "Basic " + Convert.ToBase64String ( invalidUtf8 ) ];
                yield return [ cadente, BasicHeader ( "us\0er:pass" ) ];
                yield return [ cadente, BasicHeader ( "user:pass\u001f" ) ];
                yield return [ cadente, BasicHeader ( "user:p\u007fass" ) ];
            }
        }

        [TestMethod]
        [DynamicData ( nameof ( MalformedHeaders ), DynamicDataSourceType.Method )]
        public async Task MalformedAuthorizationReturnsBadRequestWithoutValidation ( bool cadente, string authorization ) {
            var result = await SendAsync ( cadente, authorization );

            Assert.AreEqual ( HttpStatusCode.BadRequest, result.Status );
            Assert.IsNull ( result.Validated );
        }

        [TestMethod]
        [DataRow ( false )]
        [DataRow ( true )]
        public async Task MissingAuthorizationChallengesWithoutValidation ( bool cadente ) {
            var result = await SendAsync ( cadente, authorization: null );

            Assert.AreEqual ( HttpStatusCode.Unauthorized, result.Status );
            Assert.AreEqual ( "Basic realm=\"test-realm\"", result.Challenge );
            Assert.IsNull ( result.Validated );
        }

        [TestMethod]
        [DataRow ( false )]
        [DataRow ( true )]
        public async Task RejectedCredentialsReturnUnauthorized ( bool cadente ) {
            var result = await SendAsync ( cadente, BasicHeader ( "user:wrong" ), reject: true );

            Assert.AreEqual ( HttpStatusCode.Unauthorized, result.Status );
            Assert.AreEqual ( "wrong", result.Validated?.Password );
        }
    }

    /// <summary>
    /// Regression tests for <see cref="BasicAuthenticationCredentials"/> equality
    /// (SISK-BASICAUTH-EQUALS-001, 2026-12-26): equality must compare the user id
    /// and password values, never only the hash code.
    /// </summary>
    [TestClass]
    public sealed class BasicAuthTests {

        // BasicAuthenticationCredentials exposes an internal constructor; the public
        // handler path parses the Authorization header and is covered by the BasicAuth
        // integration tests. Creating the credentials directly keeps this regression
        // test independent from the parser format, which is being changed separately.
        private static readonly ConstructorInfo credentialsConstructor = typeof ( BasicAuthenticationCredentials )
            .GetConstructor ( BindingFlags.Instance | BindingFlags.NonPublic, null, new [] { typeof ( string ), typeof ( string ) }, null )
            ?? throw new InvalidOperationException ( "Could not locate BasicAuthenticationCredentials(string, string) constructor." );

        private static BasicAuthenticationCredentials CreateCredentials ( string userId, string password ) {
            return (BasicAuthenticationCredentials) credentialsConstructor.Invoke ( new object [] { userId, password } );
        }

        [TestMethod]
        public void Credentials_SameValues_AreEqual () {
            var first = CreateCredentials ( "alice", "s3cret" );
            var second = CreateCredentials ( "alice", "s3cret" );

            Assert.IsTrue ( first.Equals ( second ) );
            Assert.IsTrue ( second.Equals ( first ) );
            Assert.IsTrue ( first.Equals ( (object) second ) );
            Assert.AreEqual ( first.GetHashCode (), second.GetHashCode () );
            Assert.IsTrue ( new HashSet<BasicAuthenticationCredentials> { first }.Contains ( second ) );
        }

        [TestMethod]
        public void Credentials_DifferentValues_AreNotEqual () {
            var reference = CreateCredentials ( "alice", "s3cret" );
            var differentUser = CreateCredentials ( "bob", "s3cret" );
            var differentPassword = CreateCredentials ( "alice", "other" );

            Assert.IsFalse ( reference.Equals ( differentUser ) );
            Assert.IsFalse ( reference.Equals ( (object) differentUser ) );
            Assert.IsFalse ( reference.Equals ( differentPassword ) );
            Assert.IsFalse ( reference.Equals ( (object) differentPassword ) );
            Assert.IsFalse ( reference.Equals ( null ) );
            Assert.IsFalse ( reference.Equals ( (object?) null ) );
            Assert.IsFalse ( reference.Equals ( "alice:s3cret" ) );

            var set = new HashSet<BasicAuthenticationCredentials> { reference };
            Assert.IsFalse ( set.Contains ( differentUser ) );
            Assert.IsFalse ( set.Contains ( differentPassword ) );
        }

        [TestMethod]
        public void Credentials_WithHashCollision_AreNotEqual () {
            // Deterministic reproduction of SISK-BASICAUTH-EQUALS-001: find two
            // distinct credentials sharing a hash code (birthday search over
            // ("user"+i, "pass"+i); a collision is expected around ~10^5 iterations,
            // far below the 1_000_000 limit), then assert equality and set
            // membership still distinguish them. Fails loudly if no collision is
            // found within the limit instead of silently skipping.
            const int searchLimit = 1_000_000;

            var byHashCode = new Dictionary<int, BasicAuthenticationCredentials> ();
            BasicAuthenticationCredentials? first = null;
            BasicAuthenticationCredentials? second = null;

            for (int i = 0; i < searchLimit; i++) {
                var candidate = CreateCredentials ( "user" + i, "pass" + i );

                if (byHashCode.TryGetValue ( candidate.GetHashCode (), out var existing )) {
                    if (existing.UserId != candidate.UserId || existing.Password != candidate.Password) {
                        first = existing;
                        second = candidate;
                        break;
                    }
                }
                else {
                    byHashCode.Add ( candidate.GetHashCode (), candidate );
                }
            }

            Assert.IsNotNull ( first, $"No hash collision found within {searchLimit} iterations; the search bound needs revisiting." );
            Assert.IsNotNull ( second, $"No hash collision found within {searchLimit} iterations; the search bound needs revisiting." );

            Assert.AreEqual ( first!.GetHashCode (), second!.GetHashCode (), "The found pair must actually collide." );
            Assert.AreNotEqual ( first.UserId, second.UserId );
            Assert.AreNotEqual ( first.Password, second.Password );

            Assert.IsFalse ( first.Equals ( second ), "Distinct credentials with colliding hashes must not be equal." );
            Assert.IsFalse ( second.Equals ( first ), "Distinct credentials with colliding hashes must not be equal." );
            Assert.IsFalse ( first.Equals ( (object) second ), "Distinct credentials with colliding hashes must not be equal (object overload)." );

            var set = new HashSet<BasicAuthenticationCredentials> { first };
            Assert.IsFalse ( set.Contains ( second ), "HashSet must not treat colliding distinct credentials as the same key." );
            Assert.IsTrue ( set.Add ( second ), "HashSet must accept the colliding-but-distinct credentials as a new key." );
            Assert.AreEqual ( 2, set.Count );
        }
    }
}
