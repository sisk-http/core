using System.Net;
using Sisk.Core.Http;
using Sisk.Core.Routing;
using tests.TestUtils;

namespace tests.Tests;

[TestClass]
public sealed class AnyPathTests {

    [TestMethod]
    [DataRow ( null, "/health" )]
    [DataRow ( "/api", "/api/health" )]
    public async Task MappedAnyPathYieldsToStaticRoute ( string? prefix, string path ) {
        var specific = Route.Get ( "/health", req => new HttpResponse ( "health" ) );
        using var host = TestHost.Start ( router => {
            router.Prefix = prefix;
            router.Map ( Route.Get ( Route.AnyPath, req => new HttpResponse ( "fallback" ) ) );
            router.Map ( specific );
        } );
        using var client = TestHost.CreateClient ( host );

        Assert.AreSame ( specific, host.Router.GetRouteFromPath ( RouteMethod.Get, path ) );
        Assert.AreEqual ( "health", await client.GetStringAsync ( path ) );
        Assert.AreEqual ( "fallback", await client.GetStringAsync ( path + "/details" ) );
    }

    [TestMethod]
    [DataRow ( "/tenant/acme" )]
    [DataRow ( "/tenant/acme/a/b" )]
    public void AnyPathPreservesPrefixParameters ( string path ) {
        var router = new Router () { Prefix = "/tenant/<id>" };
        router.Map ( Route.Get ( Route.AnyPath, req => new HttpResponse () ) );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( "acme", route.Match ( path, router ).Parameters? [ "id" ] );
        Assert.IsFalse ( route.Match ( "/tenant", router ).Success );
    }

    [TestMethod]
    [DataRow ( "/api", HttpStatusCode.OK )]
    [DataRow ( "/api/a/b", HttpStatusCode.OK )]
    [DataRow ( "/api2/a", HttpStatusCode.NotFound )]
    public async Task MappedAnyPathRespectsWholeRouterPrefix ( string path, HttpStatusCode expectedStatus ) {
        using var host = TestHost.Start ( router => {
            router.Prefix = "/api";
            router.Map ( Route.Get ( Route.AnyPath, req => new HttpResponse ( "fallback" ) ) );
        } );
        using var client = TestHost.CreateClient ( host );

        using var response = await client.GetAsync ( path );
        Route? match = host.Router.GetRouteFromPath ( RouteMethod.Get, path );

        Assert.AreEqual ( response.IsSuccessStatusCode, match is not null );
        Assert.AreEqual ( response.IsSuccessStatusCode, host.Router.IsDefined ( RouteMethod.Get, path ) );
        Assert.AreEqual ( expectedStatus, response.StatusCode );
    }
}
