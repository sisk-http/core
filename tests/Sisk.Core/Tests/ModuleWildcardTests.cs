using Sisk.Core.Http;
using Sisk.Core.Routing;

namespace tests.Tests;

[TestClass]
public sealed class ModuleWildcardTests {

    [TestMethod]
    [DataRow ( "/api/files", true )]
    [DataRow ( "/api/files/", true )]
    [DataRow ( "/api/files/a/b", true )]
    [DataRow ( "/api/files2/a", false )]
    [DataRow ( "/api/assets/a", false )]
    [DataRow ( "/files/a/b", false )]
    [DataRow ( "/", false )]
    public void AnyPathMatchesOnlyWholeSegmentsUnderRouterAndModulePrefixes ( string path, bool expected ) {
        var router = new Router () { Prefix = "/api" };
        router.MapInstance ( new WildcardModule () { Prefix = "/files" } );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( expected, route.Match ( path, router ).Success );
    }

    [TestMethod]
    [DataRow ( "/assets", true )]
    [DataRow ( "/assets/a/b", true )]
    [DataRow ( "/assets2/a", false )]
    [DataRow ( "/other/path", false )]
    public void AnyPathRespectsRoutePrefixWithoutRouterPrefix ( string path, bool expected ) {
        var router = new Router ();
        router.MapInstance ( new WildcardModule () );

        Route route = router.GetDefinedRoutes ().Single ();
        Assert.AreEqual ( expected, route.Match ( path, router ).Success );
    }

    [RoutePrefix ( "/assets" )]
    private sealed class WildcardModule : RouterModule {
        [Route ( RouteMethod.Get, Route.AnyPath )]
        public HttpResponse Get ( HttpRequest req ) => new HttpResponse ( "wildcard" );
    }
}