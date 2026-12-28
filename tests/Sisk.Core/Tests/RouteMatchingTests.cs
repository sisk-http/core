// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   RouteMatchingTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

[TestClass]
public sealed class RouteMatchingTests {

    [TestMethod]
    public async Task OptionsPreflightOnGetRouteReturnsOk () {
        using var client = Server.GetHttpClient ();
        var request = new HttpRequestMessage ( HttpMethod.Options, "tests/plaintext" );
        var response = await client.SendAsync ( request );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
    }

    [TestMethod]
    public async Task OptionsOnAnyRouteExecutesAction () {
        using var client = Server.GetHttpClient ();
        var request = new HttpRequestMessage ( HttpMethod.Options, "tests/routing/any" );
        var response = await client.SendAsync ( request );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.IsTrue ( response.Headers.TryGetValues ( "X-Route-Action", out var values ) );
        Assert.AreEqual ( "any", values.Single () );
    }

    [TestMethod]
    public async Task RouteTaskActionsResolveValueAndReferenceResults () {
        using var client = Server.GetHttpClient ();

        var valueResponse = await client.GetAsync ( "tests/routing/routetask/value" );
        Assert.AreEqual ( HttpStatusCode.OK, valueResponse.StatusCode );
        Assert.AreEqual ( "int:42", await valueResponse.Content.ReadAsStringAsync () );

        var referenceResponse = await client.GetAsync ( "tests/routing/routetask/response" );
        Assert.AreEqual ( HttpStatusCode.OK, referenceResponse.StatusCode );
        Assert.AreEqual ( "routetask", await referenceResponse.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    public void RouteTaskActionIsMarkedAsAsync () {
        var route = new Route ( RouteMethod.Get, "/routetask", async RouteTask<int> () => {
            await Task.Yield ();
            return 1;
        } );

        Assert.IsTrue ( route.IsAsync );
    }

    [TestMethod]
    public async Task RegexRouteMatchesMethodAndCapturesGroups () {
        using var client = Server.GetHttpClient ();

        var getResponse = await client.GetAsync ( "tests/routing/regex/42" );
        Assert.AreEqual ( HttpStatusCode.OK, getResponse.StatusCode );
        Assert.AreEqual ( "42", await getResponse.Content.ReadAsStringAsync () );

        var postResponse = await client.PostAsync ( "tests/routing/regex/42", null );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, postResponse.StatusCode );
    }

    [TestMethod]
    public void RouterLookupKeepsMethodAndCaseSemantics () {
        var router = new Router () { MatchRoutesIgnoreCase = true };
        var postRoute = new Route ( RouteMethod.Post, "/users/<id>", ( HttpRequest req ) => new HttpResponse () );
        var regexRoute = new RegexRoute ( RouteMethod.Get, @"^/files/(?<name>[a-z]+)$", req => new HttpResponse () );

        router.Map ( postRoute );
        router.Map ( regexRoute );

        Assert.AreSame ( postRoute, router.GetRouteFromPath ( RouteMethod.Any, "/USERS/<id>" ) );
        Assert.IsTrue ( router.IsDefined ( RouteMethod.Post, "/users/123" ) );

        RouteMatch match = regexRoute.Match ( "/FILES/ABC", router );
        Assert.IsTrue ( match.Success );
        Assert.AreEqual ( "ABC", match.Parameters? [ "name" ] );
    }

    [TestMethod]
    public void RouterLookupMatchesCombinedRouteMethodFlags () {
        var router = new Router ();
        var combinedRoute = new Route ( RouteMethod.Get | RouteMethod.Post, "/combo", ( HttpRequest req ) => new HttpResponse () );

        router.Map ( combinedRoute );

        Assert.IsTrue ( router.IsDefined ( RouteMethod.Get, "/combo" ) );
        Assert.IsTrue ( router.IsDefined ( RouteMethod.Post, "/combo" ) );
        Assert.IsFalse ( router.IsDefined ( RouteMethod.Put, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Get, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Post, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Get | RouteMethod.Post, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Get | RouteMethod.Post | RouteMethod.Put, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Any, "/combo" ) );
    }

    [TestMethod]
    public void RouterLookupMatchesPartialOverlapWithCombinedRouteMethodFlags () {
        var router = new Router ();
        var combinedRoute = new Route ( RouteMethod.Post | RouteMethod.Put, "/combo", ( HttpRequest req ) => new HttpResponse () );

        router.Map ( combinedRoute );

        Assert.IsTrue ( router.IsDefined ( RouteMethod.Post, "/combo" ) );
        Assert.IsTrue ( router.IsDefined ( RouteMethod.Put, "/combo" ) );
        Assert.IsFalse ( router.IsDefined ( RouteMethod.Delete, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Get | RouteMethod.Post, "/combo" ) );
    }

    [TestMethod]
    public void RouterLookupMatchesPartialOverlapWithSingleRouteMethod () {
        var router = new Router ();
        var getRoute = new Route ( RouteMethod.Get, "/combo", ( HttpRequest req ) => new HttpResponse () );

        router.Map ( getRoute );

        Assert.IsTrue ( router.IsDefined ( RouteMethod.Get | RouteMethod.Post, "/combo" ) );
        Assert.AreSame ( getRoute, router.GetRouteFromPath ( RouteMethod.Get | RouteMethod.Post, "/combo" ) );
        Assert.IsFalse ( router.IsDefined ( RouteMethod.Post, "/combo" ) );
    }

    [TestMethod]
    public void RouterLookupMatchesCombinedRouteMethodFlagsIgnoringCase () {
        var router = new Router () { MatchRoutesIgnoreCase = true };
        var combinedRoute = new Route ( RouteMethod.Get | RouteMethod.Post, "/Combo", ( HttpRequest req ) => new HttpResponse () );

        router.Map ( combinedRoute );

        Assert.IsTrue ( router.IsDefined ( RouteMethod.Get, "/combo" ) );
        Assert.IsTrue ( router.IsDefined ( RouteMethod.Post, "/combo" ) );
        Assert.AreSame ( combinedRoute, router.GetRouteFromPath ( RouteMethod.Post, "/combo" ) );
    }

    [TestMethod]
    public async Task CombinedRouteMethodFlagsDispatchGetAndPostOnly () {
        using var host = TestHost.Start ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/combo", ( HttpRequest req ) => new HttpResponse ( "combo" ) ) );
        } );
        using var client = TestHost.CreateClient ( host );

        Assert.AreEqual ( HttpStatusCode.OK, ( await client.GetAsync ( "combo" ) ).StatusCode );
        Assert.AreEqual ( HttpStatusCode.OK, ( await client.PostAsync ( "combo", null ) ).StatusCode );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, ( await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Put, "combo" ) ) ).StatusCode );
    }

    [TestMethod]
    public void RegexRouteCacheFollowsRouterCaseOption () {
        var regexRoute = new RegexRoute ( RouteMethod.Get, @"^/files$", req => new HttpResponse () );

        Assert.IsFalse ( regexRoute.Match ( "/FILES", new Router () ).Success );
        Assert.IsTrue ( regexRoute.Match ( "/FILES", new Router () { MatchRoutesIgnoreCase = true } ).Success );

        regexRoute.Path = @"^/other$";
        Assert.IsTrue ( regexRoute.Match ( "/other", new Router () ).Success );
    }

    [TestMethod]
    [DataRow ( "tr-TR" )]
    [DataRow ( "az-Latn-AZ" )]
    public void RegexRouteIgnoreCaseIsCultureInvariant ( string cultureName ) {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUICulture = CultureInfo.CurrentUICulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo ( cultureName );
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo ( cultureName );

            var regexRoute = new RegexRoute ( RouteMethod.Get, @"^/billing$", req => new HttpResponse () );

            Assert.IsTrue ( regexRoute.Match ( "/billing", new Router () { MatchRoutesIgnoreCase = true } ).Success );
            Assert.IsTrue ( regexRoute.Match ( "/BILLING", new Router () { MatchRoutesIgnoreCase = true } ).Success );
            Assert.IsFalse ( regexRoute.Match ( "/BILLING", new Router () ).Success );
        }
        finally {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUICulture;
        }
    }

    [TestMethod]
    public void PrefixRouteMatchesWholeSegments () {
        var router = new Router ();
        var route = new PrefixRoute ( RouteMethod.Get, "/static/", null, req => new HttpResponse (), null );

        Assert.IsTrue ( route.Match ( "/static", router ).Success );
        Assert.IsTrue ( route.Match ( "/static/", router ).Success );
        Assert.IsTrue ( route.Match ( "/static/css/site.css", router ).Success );
        Assert.IsFalse ( route.Match ( "/staticfoo", router ).Success );
        Assert.IsFalse ( route.Match ( "/STATIC/a", router ).Success );
        Assert.IsTrue ( route.Match ( "/STATIC/a", new Router () { MatchRoutesIgnoreCase = true } ).Success );
    }

    [TestMethod]
    public void RootPrefixRouteMatchesAnyPath () {
        var router = new Router ();
        var route = new PrefixRoute ( RouteMethod.Get, "/", null, req => new HttpResponse (), null );

        Assert.IsTrue ( route.Match ( "/", router ).Success );
        Assert.IsTrue ( route.Match ( "/a/b", router ).Success );
    }

    [TestMethod]
    public void OnlyStaticRoutesAreCheckedForCollisions () {
        AssertStart ( r => {
            r.MapGet ( "/users/<id>", ( HttpRequest req ) => new HttpResponse () );
            r.MapGet ( "/users/<name>", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: true );

        AssertStart ( r => {
            r.Map ( new PrefixRoute ( RouteMethod.Get, "/", null, req => new HttpResponse (), null ) );
            r.MapGet ( "/", ( HttpRequest req ) => new HttpResponse () );
            r.Map ( new PrefixRoute ( RouteMethod.Get, "/static", null, req => new HttpResponse (), null ) );
            r.Map ( new RegexRoute ( RouteMethod.Get, "^/.*$", req => new HttpResponse () ) );
            r.MapGet ( "/static/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: false );
    }

    [TestMethod]
    public void CombinedGetPostRouteCollidesWithGetRoute () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapGet ( "/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void CombinedGetPostRouteCollidesWithPostRoute () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapPost ( "/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void CombinedGetPostRouteCollidesWithGetPostPutRoute () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post | RouteMethod.Put, "/x", ( HttpRequest req ) => new HttpResponse () ) );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void CombinedGetPostRouteDoesNotCollideWithPutRoute () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapPut ( "/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: false );
    }

    [TestMethod]
    public void CombinedGetPostRouteDoesNotCollideWithDifferentTemplateRoute () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapGet ( "/x/<id>", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: false );
    }

    [TestMethod]
    public void CombinedGetPostRouteCollidesWithGetRouteWhenIgnoringCase () {
        AssertStart ( r => {
            r.MatchRoutesIgnoreCase = true;
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapGet ( "/X", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void GetRouteCollidesWithCombinedGetPostRouteInReverseOrder () {
        AssertStart ( r => {
            r.MapGet ( "/x", ( HttpRequest req ) => new HttpResponse () );
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void GetAndPostRoutesDoNotCollideOnSamePath () {
        AssertStart ( r => {
            r.MapGet ( "/x", ( HttpRequest req ) => new HttpResponse () );
            r.MapPost ( "/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: false );
    }

    [TestMethod]
    public void PartiallyOverlappingMethodFlagsCollideOnSamePath () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.Map ( new Route ( RouteMethod.Post | RouteMethod.Put, "/x", ( HttpRequest req ) => new HttpResponse () ) );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void PartiallyOverlappingMethodFlagsCollideInReverseOrder () {
        AssertStart ( r => {
            r.Map ( new Route ( RouteMethod.Post | RouteMethod.Put, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
        }, shouldThrow: true );
    }

    [TestMethod]
    public void CombinedGetPostRouteDoesNotCollideWhenCollisionCheckIsDisabled () {
        AssertStart ( r => {
            r.CheckForRouteCollisions = false;
            r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/x", ( HttpRequest req ) => new HttpResponse () ) );
            r.MapGet ( "/x", ( HttpRequest req ) => new HttpResponse () );
        }, shouldThrow: false );
    }

    [TestMethod]
    public void StaticRoutesTakePrecedenceOverDynamicRoutes () {
        var router = new Router ();
        var regexRoute = new RegexRoute ( RouteMethod.Get, "^/users/me$", req => new HttpResponse () );
        var prefixRoute = new PrefixRoute ( RouteMethod.Get, "/", null, req => new HttpResponse (), null );
        var userRoute = new Route ( RouteMethod.Get, "/users/<id>", ( HttpRequest req ) => new HttpResponse () );
        var rootRoute = new Route ( RouteMethod.Get, "/", ( HttpRequest req ) => new HttpResponse () );

        router.Map ( regexRoute );
        router.Map ( prefixRoute );
        router.Map ( userRoute );
        router.Map ( rootRoute );

        AssertStart ( router, shouldThrow: false );

        CollectionAssert.AreEqual (
            new Route [] { userRoute, rootRoute, regexRoute, prefixRoute },
            router.GetDefinedRoutes () );
    }

    [TestMethod]
    public void RouterPrefixAppliesOnlyToStaticRoutes () {
        var router = new Router () { Prefix = "/api" };
        var staticRoute = new Route ( RouteMethod.Get, "/users", ( HttpRequest req ) => new HttpResponse () );
        var prefixRoute = new PrefixRoute ( RouteMethod.Get, "/files", null, req => new HttpResponse (), null );
        var regexRoute = new RegexRoute ( RouteMethod.Get, "^/regex$", req => new HttpResponse () );

        router.Map ( staticRoute );
        router.Map ( prefixRoute );
        router.Map ( regexRoute );

        Assert.AreEqual ( "/api/users", staticRoute.Path );
        Assert.AreEqual ( "/files", prefixRoute.Path );
        Assert.AreEqual ( "^/regex$", regexRoute.Path );
    }

    [TestMethod]
    public void DocumentedCustomRouteMatchesAndIsDynamic () {
        var router = new Router ();
        var route = new ExtensionRoute ( ".csv", req => new HttpResponse () );

        RouteMatch match = route.Match ( "/reports/2024.csv", router );

        Assert.IsTrue ( match.Success );
        Assert.AreEqual ( "/reports/2024", match.Parameters? [ "file" ] );
        Assert.IsFalse ( route.Match ( "/reports/2024.txt", router ).Success );
        Assert.IsFalse ( route.IsStatic );
    }

    sealed class ExtensionRoute : Route {
        public ExtensionRoute ( string extension, RouteAction action ) : base ( RouteMethod.Get, extension, action ) {
        }

        public override bool IsStatic => false;

        public override bool AllowRewrites => false;

        public override RouteMatch Match ( string requestPath, Router router ) {
            StringComparison comparison = router.MatchRoutesIgnoreCase
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!requestPath.EndsWith ( Path, comparison ))
                return RouteMatch.NotMatched;

            var parameters = new System.Collections.Specialized.NameValueCollection {
                [ "file" ] = requestPath [ ..^Path.Length ]
            };
            return new RouteMatch ( true, parameters );
        }
    }

    [TestMethod]
    public void DefaultRouteMatchUsesTemplateSemantics () {
        var route = new Route ( RouteMethod.Get, "/users/<id>/posts", ( HttpRequest req ) => new HttpResponse () );

        RouteMatch match = route.Match ( "/users/7/posts", new Router () );
        Assert.IsTrue ( match.Success );
        Assert.AreEqual ( "7", match.Parameters? [ "id" ] );

        Assert.IsFalse ( route.Match ( "/users/7", new Router () ).Success );
        Assert.IsFalse ( route.Match ( "/USERS/7/posts", new Router () ).Success );
        Assert.IsTrue ( route.Match ( "/USERS/7/posts", new Router () { MatchRoutesIgnoreCase = true } ).Success );
        Assert.IsTrue ( route.IsStatic );
        Assert.IsTrue ( route.AllowRewrites );
    }

    [TestMethod]
    public void RouteMatchPublicApi () {
        Assert.IsFalse ( RouteMatch.NotMatched.Success );
        Assert.IsNull ( RouteMatch.NotMatched.Parameters );

        var parameters = new System.Collections.Specialized.NameValueCollection { [ "a" ] = "1" };
        var match = new RouteMatch ( true, parameters );

        Assert.IsTrue ( match.Success );
        Assert.AreSame ( parameters, match.Parameters );
    }

    [TestMethod]
    public void OnPathModifiedReceivesOldAndNewPaths () {
        var route = new DelegateRoute ( "/a", isStatic: true, ( path, router ) => RouteMatch.NotMatched );
        route.PathChanges.Clear ();

        route.Path = "/b";
        route.Path = "/c";

        CollectionAssert.AreEqual ( new [] { "/a -> /b", "/b -> /c" }, route.PathChanges );
    }

    [TestMethod]
    public void RouterPrefixAppliesToCustomStaticRoutesOnly () {
        var router = new Router () { Prefix = "/api" };
        var staticRoute = new DelegateRoute ( "/items", isStatic: true, ( path, r ) => RouteMatch.NotMatched );
        var dynamicRoute = new DelegateRoute ( "/items", isStatic: false, ( path, r ) => RouteMatch.NotMatched );

        router.Map ( staticRoute );
        router.Map ( dynamicRoute );

        Assert.AreEqual ( "/api/items", staticRoute.Path );
        Assert.AreEqual ( "/items", dynamicRoute.Path );
    }

    [TestMethod]
    public void RegexRouteAttributesCreateRegexRoutesWithoutPrefix () {
        var router = new Router ();
        router.MapType<AttributeRoutes> ();

        Route [] routes = router.GetDefinedRoutes ();

        Route regexRoute = routes.Single ( r => r.Name == "regex" );
        Assert.IsInstanceOfType<RegexRoute> ( regexRoute );
        Assert.AreEqual ( @"^/regex/(?<id>\d+)$", regexRoute.Path );
        Assert.AreEqual ( "5", regexRoute.Match ( "/regex/5", router ).Parameters? [ "id" ] );

        Route useRegexRoute = routes.Single ( r => r.Name == "use-regex" );
        Assert.IsInstanceOfType<RegexRoute> ( useRegexRoute );

        Route templateRoute = routes.Single ( r => r.Name == "template" );
        Assert.AreEqual ( typeof ( Route ), templateRoute.GetType () );
        Assert.AreEqual ( "/attr/template", templateRoute.Path );

#pragma warning disable CS0618
        Assert.IsTrue ( regexRoute.UseRegex );
        Assert.IsFalse ( templateRoute.UseRegex );
#pragma warning restore CS0618
    }

    [TestMethod]
    public async Task CustomRouteParametersAreDecodedIntoRequest () {
        using var host = TestHost.Start ( r => {
            r.Map ( new DelegateRoute ( "/custom", isStatic: false,
                ( path, router ) => path.StartsWith ( "/custom/", StringComparison.Ordinal )
                    ? new RouteMatch ( true, new System.Collections.Specialized.NameValueCollection {
                        [ "value" ] = "a%20b",
                        [ "empty" ] = ""
                    } )
                    : RouteMatch.NotMatched,
                req => new HttpResponse ( $"{req.RouteParameters [ "value" ].GetString ()}|{req.RouteParameters.ContainsKey ( "empty" )}" ) ) );
        } );
        using var client = TestHost.CreateClient ( host );

        var response = await client.GetAsync ( "custom/anything" );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "a b|False", await response.Content.ReadAsStringAsync () );
        Assert.AreEqual ( HttpStatusCode.NotFound, ( await client.GetAsync ( "other" ) ).StatusCode );
    }

    [TestMethod]
    public async Task StaticRoutesWinOverEarlierRegisteredCustomRoutes () {
        using var host = TestHost.Start ( r => {
            r.Map ( new DelegateRoute ( "/", isStatic: false, ( path, router ) => new RouteMatch ( true, null ),
                req => new HttpResponse ( "custom" ) ) );
            r.MapGet ( "/exact", ( HttpRequest req ) => new HttpResponse ( "static" ) );
        } );
        using var client = TestHost.CreateClient ( host );

        Assert.AreEqual ( "static", await client.GetStringAsync ( "exact" ) );
        Assert.AreEqual ( "custom", await client.GetStringAsync ( "anything/else" ) );
    }

    [TestMethod]
    public async Task DynamicRoutesAreMatchedInRegistrationOrder () {
        using var host = TestHost.Start ( r => {
            r.Map ( new DelegateRoute ( "/first", isStatic: false, ( path, router ) => new RouteMatch ( true, null ),
                req => new HttpResponse ( "first" ) ) );
            r.Map ( new DelegateRoute ( "/second", isStatic: false, ( path, router ) => new RouteMatch ( true, null ),
                req => new HttpResponse ( "second" ) ) );
        } );
        using var client = TestHost.CreateClient ( host );

        Assert.AreEqual ( "first", await client.GetStringAsync ( "whatever" ) );
    }

    [TestMethod]
    public async Task CustomRouteMethodMismatchReturnsMethodNotAllowedOrOptionsOk () {
        using var host = TestHost.Start ( r => {
            r.Map ( new DelegateRoute ( "/m", isStatic: false, ( path, router ) => new RouteMatch ( path == "/m", null ),
                req => new HttpResponse ( "ok" ) ) );
        } );
        using var client = TestHost.CreateClient ( host );

        Assert.AreEqual ( HttpStatusCode.OK, ( await client.GetAsync ( "m" ) ).StatusCode );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, ( await client.PostAsync ( "m", null ) ).StatusCode );
        Assert.AreEqual ( HttpStatusCode.OK, ( await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "m" ) ) ).StatusCode );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task HeadPrefersExplicitRouteRegardlessOfRegistrationOrder ( bool cadente ) {
        static HttpResponse GetAction ( HttpRequest req ) => new HttpResponse ( "get" ).WithHeader ( "X-Route", "get" );
        static HttpResponse HeadAction ( HttpRequest req ) => new HttpResponse ( "head" ).WithHeader ( "X-Route", "head" );

        using var host = TestHost.Start (
            r => {
                r.MapGet ( "/get-first", GetAction );
                r.MapHead ( "/get-first", HeadAction );
                r.MapHead ( "/head-first", HeadAction );
                r.MapGet ( "/head-first", GetAction );

                r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/get-post", GetAction ) );
                r.MapHead ( "/get-post", HeadAction );
                r.MapGet ( "/head-post", GetAction );
                r.Map ( new Route ( RouteMethod.Head | RouteMethod.Post, "/head-post", HeadAction ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        foreach (string target in new [] { "get-first", "head-first", "get-post", "head-post" }) {
            using var request = new HttpRequestMessage ( HttpMethod.Head, target );
            using var response = await client.SendAsync ( request );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode, target );
            Assert.AreEqual ( "head", response.Headers.GetValues ( "X-Route" ).Single (), target );
            Assert.AreEqual ( "get", await client.GetStringAsync ( target ), target );
        }

        using var getPost = await client.PostAsync ( "get-post", null );
        using var headPost = await client.PostAsync ( "head-post", null );
        Assert.AreEqual ( "get", await getPost.Content.ReadAsStringAsync () );
        Assert.AreEqual ( "head", await headPost.Content.ReadAsStringAsync () );
    }

    [TestMethod]
    [DataRow ( false, "items/a+b%2Bc", "get", "id=a+b+c" )]
    [DataRow ( true, "items/a+b%2Bc", "get", "id=a+b+c" )]
    [DataRow ( false, "items/special", "head", "name=special" )]
    [DataRow ( true, "items/special", "head", "name=special" )]
    [DataRow ( false, "dynamic/special", "head", "name=special" )]
    [DataRow ( true, "dynamic/special", "head", "name=special" )]
    [DataRow ( false, "combo/42", "get-post", "id=42" )]
    [DataRow ( true, "combo/42", "get-post", "id=42" )]
    [DataRow ( false, "any/42", "any", "id=42" )]
    [DataRow ( true, "any/42", "any", "id=42" )]
    public async Task HeadUsesOnlyParametersOfExplicitRouteOrFirstGetFallback (
        bool cadente,
        string target,
        string expectedRoute,
        string expectedParameters ) {
        static HttpResponse Capture ( HttpRequest req, string route ) {
            var parameters = req.RouteParameters;
            var pairs = parameters.Keys.Select ( key => $"{key}={parameters [ key ].GetString ()}" );
            return new HttpResponse ()
                .WithHeader ( "X-Route", route )
                .WithHeader ( "X-Parameters", string.Join ( ",", pairs ) );
        }

        using var host = TestHost.Start (
            r => {
                r.MapGet ( "/items/<id>", ( HttpRequest req ) => Capture ( req, "get" ) );
                r.Map ( new RegexRoute ( RouteMethod.Get, @"^/items/(?<slug>.+)$", req => Capture ( req, "regex" ) ) );
                r.Map ( new PrefixRoute ( RouteMethod.Any, "/dynamic", null, req => new HttpResponse ( 404 ), null ) );
                r.Map ( new RegexRoute ( RouteMethod.Head, @"^/(?:items|dynamic)/(?<name>special)$", req => Capture ( req, "head" ) ) );

                r.Map ( new Route ( RouteMethod.Get | RouteMethod.Post, "/combo/<id>", ( HttpRequest req ) => Capture ( req, "get-post" ) ) );
                r.MapAny ( "/any/<id>", ( HttpRequest req ) => Capture ( req, "any" ) );
                r.Map ( new PrefixRoute ( RouteMethod.Any, "/", null, req => new HttpResponse ( 404 ), null ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var request = new HttpRequestMessage ( HttpMethod.Head, target );
        using var response = await client.SendAsync ( request );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( expectedRoute, response.Headers.GetValues ( "X-Route" ).Single () );
        Assert.AreEqual ( expectedParameters, response.Headers.GetValues ( "X-Parameters" ).Single () );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task HeadOnlyRouteRejectsGetAndPost ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapHead ( "/head-only", ( HttpRequest req ) => new HttpResponse () ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var request = new HttpRequestMessage ( HttpMethod.Head, "head-only" );
        using var head = await client.SendAsync ( request );
        using var get = await client.GetAsync ( "head-only" );
        using var post = await client.PostAsync ( "head-only", null );
        Assert.AreEqual ( HttpStatusCode.OK, head.StatusCode );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, get.StatusCode );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, post.StatusCode );
    }

    static string? GetAllowHeader ( HttpResponseMessage response ) {
        if (response.Headers.TryGetValues ( "Allow", out var values ))
            return string.Join ( ", ", values );

        if (response.Content.Headers.TryGetValues ( "Allow", out var contentValues ))
            return string.Join ( ", ", contentValues );

        return null;
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task MethodNotAllowedIncludesAllowForGetOnlyRoute ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/get-only", ( HttpRequest req ) => new HttpResponse ( "ok" ) ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var response = await client.PostAsync ( "get-only", null );

        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, response.StatusCode );
        // HEAD is advertised for GET routes, mirroring the router's method matching.
        Assert.AreEqual ( "GET, HEAD", GetAllowHeader ( response ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task MethodNotAllowedIncludesAllowForCombinedAndUnionRoutes ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.Map ( RouteMethod.Get | RouteMethod.Post, "/get-post", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/union", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapPost ( "/union", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var combinedResponse = await client.DeleteAsync ( "get-post" );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, combinedResponse.StatusCode );
        Assert.AreEqual ( "GET, POST, HEAD", GetAllowHeader ( combinedResponse ) );

        using var unionResponse = await client.DeleteAsync ( "union" );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, unionResponse.StatusCode );
        Assert.AreEqual ( "GET, POST, HEAD", GetAllowHeader ( unionResponse ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task SyntheticOptionsIncludesAllowForGetOnlyRoute ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/get-only", ( HttpRequest req ) => new HttpResponse ( "ok" ) ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var response = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "get-only" ) );

        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        Assert.AreEqual ( "GET, HEAD", GetAllowHeader ( response ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task AnyAndExplicitOptionsRoutesExecuteHandlerWithoutSyntheticAllow ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.MapAny ( "/any", ( HttpRequest req ) => {
                    HttpResponse response = new HttpResponse ( "any" );
                    response.Headers [ "X-Route-Action" ] = "any";
                    return response;
                } );
                r.MapOptions ( "/options-only", ( HttpRequest req ) => {
                    HttpResponse response = new HttpResponse ( "options" );
                    response.Headers [ "X-Route-Action" ] = "options";
                    return response;
                } );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var anyResponse = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "any" ) );
        Assert.AreEqual ( HttpStatusCode.OK, anyResponse.StatusCode );
        Assert.IsTrue ( anyResponse.Headers.TryGetValues ( "X-Route-Action", out var anyValues ) );
        Assert.AreEqual ( "any", anyValues.Single () );
        Assert.IsNull ( GetAllowHeader ( anyResponse ) );

        using var optionsResponse = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "options-only" ) );
        Assert.AreEqual ( HttpStatusCode.OK, optionsResponse.StatusCode );
        Assert.IsTrue ( optionsResponse.Headers.TryGetValues ( "X-Route-Action", out var optionsValues ) );
        Assert.AreEqual ( "options", optionsValues.Single () );
        Assert.IsNull ( GetAllowHeader ( optionsResponse ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task CustomMethodNotAllowedAllowIsPreserved ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.MethodNotAllowedErrorHandler = context => {
                    HttpResponse response = new HttpResponse ( HttpStatusCode.MethodNotAllowed );
                    if (context.Request.Path.Contains ( "custom" ))
                        response.Headers.Allow = "CUSTOM";
                    return response;
                };
                r.MapGet ( "/custom-allow", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/plain", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var customResponse = await client.PostAsync ( "custom-allow", null );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, customResponse.StatusCode );
        Assert.AreEqual ( "CUSTOM", GetAllowHeader ( customResponse ) );

        using var plainResponse = await client.PostAsync ( "plain", null );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, plainResponse.StatusCode );
        Assert.AreEqual ( "GET, HEAD", GetAllowHeader ( plainResponse ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task CustomMethodNotAllowedAllowIsOnlyAddedTo405Responses ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.MethodNotAllowedErrorHandler = context => {
                    if (context.Request.Path.Contains ( "401", StringComparison.Ordinal ))
                        return new HttpResponse ( HttpStatusCode.Unauthorized ) {
                            Headers = new () {
                                WWWAuthenticate = "Bearer"
                            }
                        };

                    if (context.Request.Path.Contains ( "403", StringComparison.Ordinal ))
                        return new HttpResponse ( HttpStatusCode.Forbidden );

                    if (context.Request.Path.Contains ( "404", StringComparison.Ordinal ))
                        return new HttpResponse ( HttpStatusCode.NotFound );

                    if (context.Request.Path.Contains ( "200", StringComparison.Ordinal ))
                        return new HttpResponse ( HttpStatusCode.OK );

                    if (context.Request.Path.Contains ( "custom", StringComparison.Ordinal )) {
                        HttpResponse response = new HttpResponse ( HttpStatusCode.MethodNotAllowed );
                        response.Headers.Allow = "CUSTOM";
                        return response;
                    }

                    return new HttpResponse ( HttpStatusCode.MethodNotAllowed );
                };
                r.MapGet ( "/status-401", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/status-403", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/status-404", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/status-200", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/plain-405", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
                r.MapGet ( "/custom-405", ( HttpRequest req ) => new HttpResponse ( "ok" ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var unauthorizedResponse = await client.PostAsync ( "status-401", null );
        Assert.AreEqual ( HttpStatusCode.Unauthorized, unauthorizedResponse.StatusCode );
        Assert.IsTrue ( unauthorizedResponse.Headers.TryGetValues ( "WWW-Authenticate", out var wwwAuthenticateValues ) );
        Assert.AreEqual ( "Bearer", wwwAuthenticateValues.Single () );
        Assert.IsNull ( GetAllowHeader ( unauthorizedResponse ) );

        using var forbiddenResponse = await client.PostAsync ( "status-403", null );
        Assert.AreEqual ( HttpStatusCode.Forbidden, forbiddenResponse.StatusCode );
        Assert.IsNull ( GetAllowHeader ( forbiddenResponse ) );

        using var notFoundResponse = await client.PostAsync ( "status-404", null );
        Assert.AreEqual ( HttpStatusCode.NotFound, notFoundResponse.StatusCode );
        Assert.IsNull ( GetAllowHeader ( notFoundResponse ) );

        using var okResponse = await client.PostAsync ( "status-200", null );
        Assert.AreEqual ( HttpStatusCode.OK, okResponse.StatusCode );
        Assert.IsNull ( GetAllowHeader ( okResponse ) );

        using var plainResponse = await client.PostAsync ( "plain-405", null );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, plainResponse.StatusCode );
        Assert.AreEqual ( "GET, HEAD", GetAllowHeader ( plainResponse ) );

        using var customResponse = await client.PostAsync ( "custom-405", null );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, customResponse.StatusCode );
        Assert.AreEqual ( "CUSTOM", GetAllowHeader ( customResponse ) );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task DynamicRoutesIncludeAllowInMethodNotAllowedAndSyntheticOptions ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.Map ( new PrefixRoute ( RouteMethod.Post, "/prefix", null, req => new HttpResponse ( "prefix" ), null ) );
                r.Map ( new RegexRoute ( RouteMethod.Get | RouteMethod.Put, @"^/regex/(?<id>\d+)$", req => new HttpResponse ( "regex" ) ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        using var prefixResponse = await client.GetAsync ( "prefix/x" );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, prefixResponse.StatusCode );
        Assert.AreEqual ( "POST", GetAllowHeader ( prefixResponse ) );

        using var prefixOptionsResponse = await client.SendAsync ( new HttpRequestMessage ( HttpMethod.Options, "prefix/x" ) );
        Assert.AreEqual ( HttpStatusCode.OK, prefixOptionsResponse.StatusCode );
        Assert.AreEqual ( "POST", GetAllowHeader ( prefixOptionsResponse ) );

        using var regexResponse = await client.DeleteAsync ( "regex/42" );
        Assert.AreEqual ( HttpStatusCode.MethodNotAllowed, regexResponse.StatusCode );
        Assert.AreEqual ( "GET, PUT, HEAD", GetAllowHeader ( regexResponse ) );
    }

    [TestMethod]
    public async Task ForceTrailingSlashRespectsAllowRewrites () {
        using var host = TestHost.Start ( r => {
            r.MapGet ( "/static", ( HttpRequest req ) => new HttpResponse ( "static" ) );
            r.Map ( new DelegateRoute ( "/dynamic", isStatic: false, ( path, router ) => new RouteMatch ( path.StartsWith ( "/dynamic", StringComparison.Ordinal ), null ),
                req => new HttpResponse ( "dynamic" ) ) );
            r.Map ( new PrefixRoute ( RouteMethod.Get, "/prefix", null, req => new HttpResponse ( "prefix" ), null ) );
        }, config => config.ForceTrailingSlash = true );
        using var client = TestHost.CreateClient ( host );

        var staticResponse = await client.GetAsync ( "static" );
        Assert.AreEqual ( HttpStatusCode.TemporaryRedirect, staticResponse.StatusCode );
        Assert.AreEqual ( "/static/", staticResponse.Headers.Location?.OriginalString );

        var dynamicResponse = await client.GetAsync ( "dynamic" );
        Assert.AreEqual ( HttpStatusCode.OK, dynamicResponse.StatusCode );
        Assert.AreEqual ( "dynamic", await dynamicResponse.Content.ReadAsStringAsync () );

        var prefixResponse = await client.GetAsync ( "prefix" );
        Assert.AreEqual ( HttpStatusCode.OK, prefixResponse.StatusCode );
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task ForceTrailingSlashRedirectDoesNotReturnProtocolRelativeLocation ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.MapGet ( "/<name>", ( HttpRequest req ) => new HttpResponse ( "ok" ) ),
            config => {
                config.ForceTrailingSlash = true;
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        var uri = new Uri ( host.HttpServer.ListeningPrefixes [ 0 ] );

        (string Target, string Location) [] cases = [
            ("/static", "/static/"),
            ("//evil.example.com", "/evil.example.com/"),
            ("///evil.example.com", "/evil.example.com/"),
            ("/\\evil.example.com", "/evil.example.com/"),
            ("//evil.example.com?a=1", "/evil.example.com/?a=1")
        ];

        foreach (var (target, expectedLocation) in cases) {
            using var cts = new CancellationTokenSource ( TimeSpan.FromSeconds ( 5 ) );
            using var tcp = new TcpClient ();
            await tcp.ConnectAsync ( uri.Host, uri.Port, cts.Token );

            await using var stream = tcp.GetStream ();
            await stream.WriteAsync ( Encoding.ASCII.GetBytes (
                $"GET {target} HTTP/1.1\r\nHost: {uri.Authority}\r\nConnection: close\r\n\r\n" ), cts.Token );

            using var reader = new StreamReader ( stream, Encoding.ASCII );
            string [] lines = ( await reader.ReadToEndAsync ( cts.Token ) ).Split ( "\r\n" );
            string? location = lines
                .FirstOrDefault ( line => line.StartsWith ( "Location:", StringComparison.OrdinalIgnoreCase ) )?
                [ "Location:".Length.. ]
                .Trim ();

            StringAssert.StartsWith ( lines [ 0 ], "HTTP/1.1 307", target );
            Assert.AreEqual ( expectedLocation, location, target );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RouteParametersUsePathDecodingSemantics ( bool cadente ) {
        using var host = TestHost.Start (
            r => {
                r.MapGet ( "/items/<id>", ( HttpRequest req ) => new HttpResponse ( req.RouteParameters [ "id" ].GetString () ) );
                r.Map ( new RegexRoute ( RouteMethod.Get, @"^/regex/(?<value>.+)$", req => new HttpResponse ( req.RouteParameters [ "value" ].GetString () ) ) );
            },
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        // A literal '+' in a path segment is not a space: only %20 decodes to a space,
        // and decoding happens exactly once (%252B decodes to %2B, not to '+').
        (string Target, string Expected) [] cases = [
            ("items/a+b", "a+b"),
            ("items/a%2Bb", "a+b"),
            ("items/a%20b", "a b"),
            ("items/a%252Bb", "a%2Bb"),
            ("items/a%C3%A7%C3%A3o", "ação"),
            ("items/a%2Fb", "a/b"),
            ("regex/a+b", "a+b"),
            ("regex/a%2Bb", "a+b")
        ];

        foreach (var (target, expected) in cases) {
            using var response = await client.GetAsync ( target );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode, target );
            Assert.AreEqual ( expected, await response.Content.ReadAsStringAsync (), target );
        }
    }

    [TestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RewriteEncodesParametersWithPathSemantics ( bool cadente ) {
        using var host = TestHost.Start (
            r => r.Rewrite ( "/old/<name>", "/new/<name>" ),
            config => {
                if (cadente)
                    config.Engine = new CadenteHttpServerEngine ();
            } );
        using var client = TestHost.CreateClient ( host );

        // Rewrite targets are paths: a space must become %20 (not '+') and a
        // literal '+' must become %2B so the destination decodes back faithfully.
        (string Target, string ExpectedLocation) [] cases = [
            ("old/a%20b", "/new/a%20b"),
            ("old/a+b", "/new/a%2Bb"),
            ("old/a%2Bb", "/new/a%2Bb")
        ];

        foreach (var (target, expectedLocation) in cases) {
            using var response = await client.GetAsync ( target );
            Assert.AreEqual ( HttpStatusCode.Found, response.StatusCode, target );
            Assert.AreEqual ( expectedLocation, response.Headers.Location?.OriginalString, target );
        }
    }

    sealed class DelegateRoute : Route {
        readonly Func<string, Router, RouteMatch> matcher;
        readonly bool isStatic;

        public List<string> PathChanges { get; } = new ();

        public DelegateRoute ( string path, bool isStatic, Func<string, Router, RouteMatch> matcher, RouteAction? action = null )
            : base ( RouteMethod.Get, path, action ?? ( req => new HttpResponse () ) ) {
            this.matcher = matcher;
            this.isStatic = isStatic;
        }

        public override bool IsStatic => isStatic;

        public override bool AllowRewrites => isStatic;

        public override RouteMatch Match ( string requestPath, Router router ) => matcher ( requestPath, router );

        protected override void OnPathModified ( string oldPath, string newPath ) {
            PathChanges.Add ( $"{oldPath} -> {newPath}" );
        }
    }

    [RoutePrefix ( "/attr" )]
    sealed class AttributeRoutes {
        [RegexRoute ( RouteMethod.Get, @"^/regex/(?<id>\d+)$", Name = "regex" )]
        public static HttpResponse Regex ( HttpRequest req ) => new HttpResponse ();

        [Route ( RouteMethod.Get, @"^/use-regex$", Name = "use-regex", UseRegex = true )]
        public static HttpResponse UseRegex ( HttpRequest req ) => new HttpResponse ();

        [RouteGet ( "/template", Name = "template" )]
        public static HttpResponse Template ( HttpRequest req ) => new HttpResponse ();
    }

    static void AssertStart ( Action<Router> setup, bool shouldThrow ) {
        var router = new Router ();
        setup ( router );
        AssertStart ( router, shouldThrow );
    }

    static void AssertStart ( Router router, bool shouldThrow ) {
        using var host = HttpServer.CreateBuilder ( ListeningPort.GetRandomPort ().Port ).UseRouter ( router ).Build ();

        if (shouldThrow) {
            Assert.ThrowsException<ArgumentException> ( () => host.Start ( verbose: false, preventHault: false ) );
        }
        else {
            host.Start ( verbose: false, preventHault: false );
        }
    }

    [TestMethod]
    public async Task FileServerServesOnlyItsPrefix () {
        using var client = Server.GetHttpClient ();

        var fileResponse = await client.GetAsync ( "tests/routing/files/sample.txt" );
        Assert.AreEqual ( HttpStatusCode.OK, fileResponse.StatusCode );
        Assert.AreEqual ( "prefix", await fileResponse.Content.ReadAsStringAsync () );

        var siblingResponse = await client.GetAsync ( "tests/routing/filesfoo/sample.txt" );
        Assert.AreEqual ( HttpStatusCode.NotFound, siblingResponse.StatusCode );

        var staticResponse = await client.GetAsync ( "tests/routing/files/static" );
        Assert.AreEqual ( HttpStatusCode.OK, staticResponse.StatusCode );
        Assert.AreEqual ( "static", await staticResponse.Content.ReadAsStringAsync () );
    }
}
