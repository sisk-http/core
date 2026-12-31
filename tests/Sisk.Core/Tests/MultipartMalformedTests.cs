// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   MultipartMalformedTests.cs
// Repository:  https://github.com/sisk-http/core

using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace tests.Tests;

[TestClass]
public class MultipartMalformedTests {
    private const string Boundary = "B";
    private const string ContentType = "multipart/form-data; boundary=B";

    private static string Part ( string contentDisposition, string value = "value" ) {
        return $"--{Boundary}\r\nContent-Disposition: {contentDisposition}\r\n\r\n{value}\r\n--{Boundary}--\r\n";
    }

    private static async Task<HttpResponseMessage> PostRawAsync ( HttpClient client, string route, string contentType, string body ) {
        var request = new HttpRequestMessage ( HttpMethod.Post, route );
        var content = new ByteArrayContent ( Encoding.UTF8.GetBytes ( body ) );
        content.Headers.TryAddWithoutValidation ( "Content-Type", contentType );
        request.Content = content;
        return await client.SendAsync ( request );
    }

    [DataTestMethod]
    [DataRow ( "tests/httprequest/getMultipartFormContent", "form-data; name=\"field" )]
    [DataRow ( "tests/httprequest/getMultipartFormContent", "form-data; name=" )]
    [DataRow ( "tests/httprequest/getMultipartFormContent", "form-data; name=\"field\"; filename=\"a.txt" )]
    [DataRow ( "tests/httprequest/getMultipartFormContent", ";;;" )]
    [DataRow ( "tests/httprequest/getMultipartFormContent", "" )]
    [DataRow ( "tests/multipart/echo", "form-data; name=\"field" )]
    [DataRow ( "tests/multipart/echo", "form-data; name=" )]
    [DataRow ( "tests/multipart/echo", "form-data; name=\"field\"; filename=\"a.txt" )]
    [DataRow ( "tests/multipart/echo", ";;;" )]
    [DataRow ( "tests/multipart/echo", "" )]
    public async Task MalformedContentDisposition_ServerReturnsBadRequest ( string route, string contentDisposition ) {
        using (var client = Server.GetHttpClient ()) {
            var response = await PostRawAsync ( client, route, ContentType, Part ( contentDisposition ) );
            Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode, $"Route {route} with Content-Disposition '{contentDisposition}' should return 400, got {(int) response.StatusCode}." );
        }
    }

    [DataTestMethod]
    [DataRow ( "tests/httprequest/getMultipartFormContent" )]
    [DataRow ( "tests/multipart/echo" )]
    public async Task ContentDispositionWithoutName_ServerReturnsBadRequest ( string route ) {
        using (var client = Server.GetHttpClient ()) {
            var response = await PostRawAsync ( client, route, ContentType, Part ( "form-data" ) );
            Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode );
        }
    }

    [TestMethod]
    public async Task ValidPart_ServerReturnsOk () {
        using (var client = Server.GetHttpClient ()) {
            var response = await PostRawAsync ( client, "tests/multipart/echo", ContentType, Part ( "form-data; name=\"field\"" ) );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
            var echoed = await response.Content.ReadFromJsonAsync<List<SimpleMultipartObjectInfo>> ();
            Assert.IsNotNull ( echoed );
            Assert.AreEqual ( 1, echoed.Count );
            Assert.AreEqual ( "field", echoed [ 0 ].Name );
            Assert.AreEqual ( "value", echoed [ 0 ].Value );
        }
    }

    [DataTestMethod]
    [DataRow ( "multipart/form-data; BOUNDARY=B" )]
    [DataRow ( "multipart/form-data; Boundary=B" )]
    [DataRow ( "multipart/form-data; boundary=B" )]
    [DataRow ( "MULTIPART/FORM-DATA; boundary=B" )]
    public async Task BoundaryParameterCaseInsensitive_ServerParsesField ( string contentType ) {
        using (var client = Server.GetHttpClient ()) {
            var response = await PostRawAsync ( client, "tests/multipart/echo", contentType, Part ( "form-data; name=\"field\"" ) );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode, $"Content-Type '{contentType}' should return 200, got {(int) response.StatusCode}." );
            var echoed = await response.Content.ReadFromJsonAsync<List<SimpleMultipartObjectInfo>> ();
            Assert.IsNotNull ( echoed );
            Assert.AreEqual ( 1, echoed.Count );
            Assert.AreEqual ( "field", echoed [ 0 ].Name );
            Assert.AreEqual ( "value", echoed [ 0 ].Value );
        }
    }

    [TestMethod]
    public async Task TwoPartsOneMalformed_EchoReturnsBadRequest () {
        using (var client = Server.GetHttpClient ()) {
            string body =
                $"--{Boundary}\r\nContent-Disposition: form-data; name=\"good\"\r\n\r\ngood-value\r\n" +
                $"--{Boundary}\r\nContent-Disposition: form-data; name=\"bad\r\n\r\nbad-value\r\n" +
                $"--{Boundary}--\r\n";
            var response = await PostRawAsync ( client, "tests/multipart/echo", ContentType, body );
            Assert.AreEqual ( HttpStatusCode.BadRequest, response.StatusCode );
        }
    }
}
