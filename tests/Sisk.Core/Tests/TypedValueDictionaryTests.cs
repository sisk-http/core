// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   TypedValueDictionaryTests.cs
// Repository:  https://github.com/sisk-http/core

using Sisk.Core.Entity;

namespace Sisk.Core.Tests;

[TestClass]
public class TypedValueDictionaryTests {

    [TestMethod]
    public void DictionarySupportsCaseInsensitiveKeys () {
        var dictionary = new TypedValueDictionary ( StringComparer.OrdinalIgnoreCase );

        dictionary.Add ( "KEY-1", 1 );

        Assert.IsTrue ( dictionary.TryGetValue ( "key-1", out int value ) );
        Assert.AreEqual ( 1, value );
        Assert.AreEqual ( 1, dictionary.Count );
    }

    [TestMethod]
    public void DictionaryEnumeratesCurrentEntries () {
        var dictionary = new TypedValueDictionary ( StringComparer.OrdinalIgnoreCase ) {
            [ "initial" ] = null
        };
        var keys = dictionary.Keys;
        var values = dictionary.Values;

        CollectionAssert.AreEqual ( new [] { "initial" }, keys.ToArray () );
        Assert.IsTrue ( keys.Contains ( "INITIAL" ) );
        CollectionAssert.AreEqual ( new object? [] { null }, values.ToArray () );

        dictionary.Clear ();
        dictionary.Add ( "new", 42 );

        // Keys/Values are live views over the backing dictionary, not snapshots.
        CollectionAssert.AreEqual ( new [] { "new" }, keys.ToArray () );
        Assert.AreEqual ( 42, dictionary.GetValue ( "new" ) );
    }

    [TestMethod]
    public async Task GetOrAddAsyncReturnsExistingValueWithoutInvokingFactory () {
        var dictionary = new TypedValueDictionary ();
        dictionary.Set ( "existing" );

        string value = await dictionary.GetOrAddAsync ( () => Task.FromResult ( "factory result" ) );

        Assert.AreEqual ( "existing", value );
        Assert.AreEqual ( "existing", dictionary.Get<string> () );
    }

    [TestMethod]
    public async Task GetOrAddAsyncAddsFactoryResultWhenValueIsMissing () {
        var dictionary = new TypedValueDictionary ();

        string value = await dictionary.GetOrAddAsync ( () => Task.FromResult ( "factory result" ) );

        Assert.AreEqual ( "factory result", value );
        Assert.AreEqual ( "factory result", dictionary.Get<string> () );
    }
}
