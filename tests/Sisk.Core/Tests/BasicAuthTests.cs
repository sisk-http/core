// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   BasicAuthTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Reflection;
using Sisk.BasicAuth;

namespace Sisk.Core.Tests {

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
