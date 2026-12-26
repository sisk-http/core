using Sisk.Cadente.CoreEngine;
using Sisk.Core.Http;

namespace tests.Tests;

[TestClass]
public sealed class CadenteListeningHostTests {
    [TestMethod]
    public void Start_EmptyPorts_ThrowsBeforeCreatingHosts () {
        AssertInvalidHost ( new ListeningHost (), "No ListeningPort prefix have been defined on this ListeningHost." );
    }

    [TestMethod]
    public void Start_DifferentPaths_ThrowsBeforeCreatingHosts () {
        var host = new ListeningHost (
            new ListeningPort ( false, "127.0.0.1", 8081, "/first" ),
            new ListeningPort ( false, "127.0.0.1", 8082, "/second" ) );

        AssertInvalidHost ( host, "All ListeningPorts defined on this ListeningHost must share the same path." );
    }

    [TestMethod]
    public void Start_InvalidPath_ThrowsBeforeCreatingHosts () {
        var host = new ListeningHost ( new ListeningPort ( false, "127.0.0.1", 8081, "invalid" ) );

        AssertInvalidHost ( host, "The ListeningPort path must start with /." );
    }

    private static void AssertInvalidHost ( ListeningHost invalidHost, string expectedMessage ) {
        int hostsCreated = 0;
        var configuration = new HttpServerConfiguration {
            Engine = new CadenteHttpServerEngine ( _ => hostsCreated++ )
        };
        configuration.ListeningHosts.Add ( new ListeningHost ( new ListeningPort ( false, "127.0.0.1", 8080 ) ) );
        configuration.ListeningHosts.Add ( invalidHost );

        using var server = new HttpServer ( configuration );
        var exception = Assert.ThrowsException<InvalidOperationException> ( () => server.Start () );

        Assert.AreEqual ( expectedMessage, exception.Message );
        Assert.AreEqual ( 0, hostsCreated );
    }
}
