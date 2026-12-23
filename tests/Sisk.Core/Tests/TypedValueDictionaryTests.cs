using System.Collections;
using Sisk.Cadente.CoreEngine;
using Sisk.Core.Entity;
using Sisk.Core.Http;

namespace Sisk.Core.Tests;

[TestClass]
public class TypedValueDictionaryTests {

    [TestMethod]
    public void ThreadSafeDictionarySupportsConcurrentReadsAndWrites () {
        const int operationCount = 2_000;
        var dictionary = new TypedValueDictionary ( StringComparer.OrdinalIgnoreCase, threadSafe: true );

        Parallel.For ( 0, operationCount, index => {
            dictionary.Add ( $"KEY-{index}", index );
            Assert.IsTrue ( dictionary.TryGetValue ( $"key-{index}", out int value ) );
            Assert.AreEqual ( index, value );
        } );

        Assert.AreEqual ( operationCount, dictionary.Count );
    }

    [TestMethod]
    public void ThreadSafeDictionaryEnumeratesSnapshots () {
        var dictionary = new TypedValueDictionary ( StringComparer.OrdinalIgnoreCase, threadSafe: true ) {
            [ "initial" ] = null
        };
        var keys = dictionary.Keys;
        var values = dictionary.Values;
        using var enumerator = dictionary.GetEnumerator ();
        var nonGenericEnumerator = ((IEnumerable) dictionary).GetEnumerator ();

        dictionary.Clear ();
        dictionary.Add ( "new", 42 );

        CollectionAssert.AreEqual ( new [] { "initial" }, keys.ToArray () );
        Assert.IsTrue ( keys.Contains ( "INITIAL" ) );
        CollectionAssert.AreEqual ( new object? [] { null }, values.ToArray () );
        Assert.IsTrue ( enumerator.MoveNext () );
        Assert.AreEqual ( new KeyValuePair<string, object?> ( "initial", null ), enumerator.Current );
        Assert.IsTrue ( nonGenericEnumerator.MoveNext () );
        Assert.AreEqual ( enumerator.Current, nonGenericEnumerator.Current );
        Assert.IsFalse ( enumerator.MoveNext () );
        Assert.IsFalse ( nonGenericEnumerator.MoveNext () );
    }

    [TestMethod]
    public async Task GetOrAddAsyncDoesNotOverwriteValueAddedWhileFactoryIsPending () {
        var dictionary = new TypedValueDictionary ( threadSafe: true );
        var factoryResult = new TaskCompletionSource<string> ( TaskCreationOptions.RunContinuationsAsynchronously );

        Task<string> pending = dictionary.GetOrAddAsync ( () => factoryResult.Task );
        string added = dictionary.GetOrAdd ( () => "added first" );
        factoryResult.SetResult ( "factory completed later" );

        Assert.AreEqual ( added, await pending );
        Assert.AreEqual ( added, dictionary.Get<string> () );
    }

    [DataTestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task RequestBagUsesServerSynchronizationSetting ( bool enableSynchronization ) {
        int port = ListeningPort.GetRandomPort ().Port;
        string url = $"http://127.0.0.1:{port}/";
        using var host = HttpServer.CreateBuilder ()
            .UseListeningPort ( url )
            .UseEngine ( new CadenteHttpServerEngine () )
            .UseConfiguration ( configuration => {
                if (enableSynchronization) {
                    configuration.SyncronizedHttpContext = true;
                }
            } )
            .UseRouter ( router => router.MapGet ( "/", request => new HttpResponse ( request.Bag.ThreadSafe.ToString () ) ) )
            .Build ();

        host.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds ( 5 ) };
        Assert.AreEqual ( enableSynchronization.ToString (), await client.GetStringAsync ( url ) );
    }
}
