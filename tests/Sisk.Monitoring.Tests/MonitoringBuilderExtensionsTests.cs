using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Sisk.Core.Http;
using Sisk.Core.Http.Hosting;
using Sisk.Core.Routing;

namespace Sisk.Monitoring.Tests;

[TestClass]
public sealed class MonitoringBuilderExtensionsTests {

    static HttpRequestMessage CreateAuthorizedRequest ( string path ) {
        var request = new HttpRequestMessage ( HttpMethod.Get, path );
        request.Headers.Authorization = new AuthenticationHeaderValue ( "Basic", Convert.ToBase64String ( Encoding.UTF8.GetBytes ( "test:test" ) ) );
        return request;
    }

    static HttpServerHostContextBuilder CreateBuilder ( int port ) {
        var builder = HttpServer.CreateBuilder ()
            .UseListeningPort ( $"http://127.0.0.1:{port}/" )
            .UseConfiguration ( configuration => {
                configuration.AccessLogsStream = null;
                configuration.ErrorsLogsStream = null;
            } );

        return builder;
    }

    static int GetFreePort () {
        using var listener = new TcpListener ( IPAddress.Loopback, 0 );
        listener.Start ();
        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }

    [DataTestMethod]
    [DataRow ( false )]
    [DataRow ( true )]
    public async Task UseMonitoring_ServesStaticDashboardAndCollectsHttpMetrics ( bool useCustomMonitorFactory ) {
        int port = GetFreePort ();
        var builder = CreateBuilder ( port );

        if (useCustomMonitorFactory) {
            builder.UseMonitoring ( "/monitoring", () => new TestApplicationMonitor {
                CredentialValidator = _ => ValueTask.FromResult ( true )
            } );
        }
        else {
            builder.UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
            } );
        }

        using var server = builder
            .UseRouter ( router => {
                router.MapGet ( "/success", _ => new HttpResponse ( 200 ) );
                router.MapGet ( "/client-error", _ => new HttpResponse ( 404 ) );
                router.MapGet ( "/server-error", _ => new HttpResponse ( 500 ) );
                router.MapGet ( "/throws", HttpResponse ( HttpRequest _ ) => throw new InvalidOperationException ( "boom" ) );
                router.MapGet ( "/slow", async () => {
                    await Task.Delay ( 60 );
                    return new HttpResponse ( 200 );
                } );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using HttpResponseMessage successResponse = await client.GetAsync ( "/success" );
        using HttpResponseMessage clientErrorResponse = await client.GetAsync ( "/client-error" );
        using HttpResponseMessage serverErrorResponse = await client.GetAsync ( "/server-error" );
        using HttpResponseMessage throwsResponse = await client.GetAsync ( "/throws" );
        using HttpResponseMessage slowResponse = await client.GetAsync ( "/slow" );
        using HttpResponseMessage unmatchedResponse = await client.GetAsync ( "/missing" );

        Assert.AreEqual ( HttpStatusCode.OK, successResponse.StatusCode );
        Assert.AreEqual ( HttpStatusCode.NotFound, clientErrorResponse.StatusCode );
        Assert.AreEqual ( HttpStatusCode.InternalServerError, serverErrorResponse.StatusCode );
        Assert.AreEqual ( HttpStatusCode.InternalServerError, throwsResponse.StatusCode );
        Assert.AreEqual ( HttpStatusCode.NotFound, unmatchedResponse.StatusCode );

        using (HttpResponseMessage dashboardResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/" ) )) {
            string dashboard = await dashboardResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, dashboardResponse.StatusCode );
            StringAssert.Contains ( dashboard, "HTTP Traffic" );
            StringAssert.Contains ( dashboard, "data-http-endpoint=\"/monitoring/data\"" );
            StringAssert.Contains ( dashboard, "data-http-stat=\"p95\"" );
            StringAssert.Contains ( dashboard, "data-http-chart=\"latency\"" );
            StringAssert.Contains ( dashboard, "data-http-table=\"slowest\"" );
            StringAssert.Contains ( dashboard, "data-http-period=\"7d\"" );
            StringAssert.Contains ( dashboard, "data-theme-option=\"system\"" );
        }

        using (HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/data?period=1d" ) )) {
            Assert.AreEqual ( HttpStatusCode.OK, dataResponse.StatusCode );
            StringAssert.Contains ( dataResponse.Content.Headers.ContentType?.ToString (), "application/json" );

            using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );
            JsonElement http = payload.RootElement.GetProperty ( "http" );
            JsonElement totals = http.GetProperty ( "totals" );

            Assert.AreEqual ( 6, totals.GetProperty ( "requests" ).GetInt64 (), "Dashboard routes must not be counted." );
            Assert.AreEqual ( 2, totals.GetProperty ( "success" ).GetInt64 () );
            Assert.AreEqual ( 2, totals.GetProperty ( "clientError" ).GetInt64 () );
            Assert.AreEqual ( 2, totals.GetProperty ( "serverError" ).GetInt64 () );
            Assert.AreEqual ( 0, http.GetProperty ( "inFlight" ).GetInt64 () );
            Assert.IsTrue ( http.GetProperty ( "latency" ).GetProperty ( "max" ).GetDouble () >= 50, "Latency must include the slow route." );
            Assert.IsTrue ( http.GetProperty ( "readings" ).GetArrayLength () > 0 );
            Assert.IsTrue ( payload.RootElement.GetProperty ( "counters" ).ValueKind == JsonValueKind.Array );

            var routes = http.GetProperty ( "routes" ).EnumerateArray ()
                .ToDictionary ( route => route.GetProperty ( "route" ).GetString ()!, route => route );

            CollectionAssert.IsSubsetOf (
                new [] { "GET /success", "GET /throws", "GET /slow", "(unmatched)" },
                routes.Keys.ToArray () );
            Assert.AreEqual ( 1, routes [ "GET /throws" ].GetProperty ( "totals" ).GetProperty ( "serverError" ).GetInt64 () );
            Assert.IsTrue ( routes [ "GET /slow" ].GetProperty ( "latency" ).GetProperty ( "p95" ).GetDouble () >= 50 );

            string issuesHtml = payload.RootElement.GetProperty ( "issues" ).GetString ()!;
            StringAssert.Contains ( issuesHtml, "System.InvalidOperationException" );
            StringAssert.Contains ( issuesHtml, "GET /throws" );
            StringAssert.Contains ( issuesHtml, "boom" );
            StringAssert.Contains ( issuesHtml, "href=\"/monitoring/errors/", "Recent exceptions must link to the issue page." );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_DoesNotTrackClientMethodTokensAsRoutes () {
        int port = GetFreePort ();

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
            } )
            .UseRouter ( router => {
                router.MapAny ( "/any", _ => new HttpResponse ( 200 ) );
                router.MapGet ( "/late", _ => new HttpResponse ( 200 ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        for (int i = 0; i < 230; i++) {
            using HttpResponseMessage anyResponse = await client.SendAsync ( new HttpRequestMessage ( new HttpMethod ( $"X{i}" ), "/any" ) );
            Assert.AreEqual ( HttpStatusCode.OK, anyResponse.StatusCode );
        }

        using HttpResponseMessage lateResponse = await client.GetAsync ( "/late" );
        Assert.AreEqual ( HttpStatusCode.OK, lateResponse.StatusCode );

        using HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/data" ) );
        using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );

        string [] routes = payload.RootElement.GetProperty ( "http" ).GetProperty ( "routes" ).EnumerateArray ()
            .Select ( route => route.GetProperty ( "route" ).GetString ()! )
            .ToArray ();

        CollectionAssert.Contains ( routes, "GET /late" );
        CollectionAssert.Contains ( routes, "OTHER /any" );
        Assert.IsFalse ( routes.Any ( route => route.StartsWith ( 'X' ) ), "Client method tokens must not become route keys." );
    }

    [TestMethod]
    public async Task UseMonitoring_ServesCounterAndLogStreamDataEndpoints () {
        int port = GetFreePort ();
        var counter = new Counter ();
        counter.Increment ();
        counter.Increment ( 3 );

        var logStream = new LogStream ();

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.CaptureCounter ( new MonitoringDefinition<Counter> ( "Requests", counter ) { DashboardPinned = true } );
                monitor.CaptureLogStream ( new MonitoringDefinition<LogStream> ( "AppLog", logStream ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        logStream.WriteLine ( "2026-01-01 10:00:00 [Info] line one happened" );
        logStream.WriteLine ( "2026-01-01 10:00:01 [Info] line two happened" );
        logStream.Flush ();

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using (HttpResponseMessage countersResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/counters/data" ) )) {
            string countersJson = await countersResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, countersResponse.StatusCode );
            StringAssert.Contains ( countersResponse.Content.Headers.ContentType?.ToString (), "application/json" );
            StringAssert.Contains ( countersJson, "\"id\":\"Requests\"" );
            StringAssert.Contains ( countersJson, "\"value\":4" );
        }

        using (HttpResponseMessage pageResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/logstream/AppLog" ) )) {
            string pageHtml = await pageResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, pageResponse.StatusCode );
            StringAssert.Contains ( pageHtml, "data-logstream-endpoint=\"/monitoring/logstream/AppLog/data\"" );
            Assert.IsFalse ( pageHtml.Contains ( "line one happened" ), "Log stream page must be a static shell." );
        }

        using (HttpResponseMessage logResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/logstream/AppLog/data" ) )) {
            string logJson = await logResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, logResponse.StatusCode );
            StringAssert.Contains ( logJson, "\"lines\":" );
            Assert.IsTrue ( logJson.IndexOf ( "line one happened" ) < logJson.IndexOf ( "line two happened" ), "Lines must be returned oldest first." );
        }

        using (HttpResponseMessage missingResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/logstream/Unknown/data" ) )) {
            Assert.AreEqual ( HttpStatusCode.NotFound, missingResponse.StatusCode );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_ServerHealthSupportsSelectableAggregatedPeriods () {
        int port = GetFreePort ();
        DateTime now = DateTime.Now;
        var health = Enumerable.Range ( 0, 31 * 24 * 60 )
            .Select ( minute => new MonitoringHealthSnapshot (
                now - TimeSpan.FromMinutes ( minute + 1 ),
                minute % 100,
                40,
                20 ) )
            .OrderBy ( snapshot => snapshot.Timestamp )
            .ToArray ();
        var store = new MemoryMonitoringStore ( new MonitoringSnapshot ( now, [], [], health ) );

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.Store = store;
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using (HttpResponseMessage pageResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/health" ) )) {
            string pageHtml = await pageResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, pageResponse.StatusCode );
            foreach (string period in new [] { "1h", "1d", "7d", "30d" })
                StringAssert.Contains ( pageHtml, $"data-health-period=\"{period}\"" );
        }

        foreach ((string period, int maximumReadings) in new [] { ("1h", 61), ("1d", 289), ("7d", 337), ("30d", 361) }) {
            using HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( $"/monitoring/health/data?period={period}" ) );
            using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );
            int readingCount = payload.RootElement.GetProperty ( "readings" ).GetArrayLength ();

            Assert.AreEqual ( HttpStatusCode.OK, dataResponse.StatusCode );
            Assert.IsTrue ( readingCount > 1, $"Period {period} must contain a useful history." );
            Assert.IsTrue ( readingCount <= maximumReadings, $"Period {period} must be downsampled." );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_ServesMeterSeriesForTheSelectedPeriod () {
        int port = GetFreePort ();
        var responses = new Meter {
            Series = [ "2xx", "5xx" ],
            Axis = new MeterAxis { Format = value => FormattableString.Invariant ( $"{value:0.##} req" ) }
        };
        var latency = new Meter {
            Aggregation = MeterAggregation.Average,
            Periods = [ TimeSpan.FromMinutes ( 15 ), TimeSpan.FromHours ( 6 ) ],
            Axis = new MeterAxis { Maximum = 500 }
        };

        responses.Increment ( "2xx", 5 );
        latency.Increment ( "p50", 10 );
        latency.Increment ( "p50", 30 );

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Responses", responses ) );
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Latency", latency ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using (HttpResponseMessage pageResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters" ) )) {
            string pageHtml = await pageResponse.Content.ReadAsStringAsync ();

            Assert.AreEqual ( HttpStatusCode.OK, pageResponse.StatusCode );
            foreach (string period in new [] { "1h", "1d", "7d", "30d", "15m", "6h" })
                StringAssert.Contains ( pageHtml, $"data-meter-period=\"{period}\"" );
        }

        using (HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data" ) )) {
            using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );
            var periods = payload.RootElement.EnumerateArray ()
                .ToDictionary ( meter => meter.GetProperty ( "label" ).GetString ()!, meter => meter.GetProperty ( "period" ).GetString () );

            Assert.AreEqual ( HttpStatusCode.OK, dataResponse.StatusCode );
            Assert.AreEqual ( "1h", periods [ "Responses" ], "Without a period, each meter is read with its first period." );
            Assert.AreEqual ( "15m", periods [ "Latency" ] );
        }

        using (HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?period=7d" ) )) {
            using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );
            JsonElement meter = payload.RootElement.EnumerateArray ().Single ();
            JsonElement [] series = meter.GetProperty ( "series" ).EnumerateArray ().ToArray ();
            JsonElement [] readings = meter.GetProperty ( "readings" ).EnumerateArray ().ToArray ();

            Assert.AreEqual ( "Responses", meter.GetProperty ( "label" ).GetString (), "Meters that do not offer the period are left out." );
            Assert.AreEqual ( "Sum", meter.GetProperty ( "aggregation" ).GetString () );
            CollectionAssert.AreEqual (
                new [] { "0 req", "1.25 req", "2.5 req", "3.75 req", "5 req" },
                meter.GetProperty ( "axis" ).GetProperty ( "ticks" ).EnumerateArray ().Select ( item => item.GetString () ).ToArray (),
                "The axis labels must be written with the meter format." );
            Assert.AreEqual ( "5 req", series [ 0 ].GetProperty ( "summaryText" ).GetString () );
            Assert.AreEqual ( "5 req", readings [ ^1 ].GetProperty ( "texts" ) [ 0 ].GetString () );
            CollectionAssert.AreEqual ( new [] { "2xx", "5xx" }, series.Select ( item => item.GetProperty ( "name" ).GetString () ).ToArray () );
            Assert.AreEqual ( 5, series [ 0 ].GetProperty ( "summary" ).GetDouble () );
            Assert.AreEqual ( 0, series [ 1 ].GetProperty ( "summary" ).GetDouble () );
            Assert.IsTrue ( readings.Length is > 1 and <= 120, "The period must be downsampled." );
            Assert.AreEqual ( 5, readings [ ^1 ].GetProperty ( "values" ) [ 0 ].GetDouble () );
        }

        using (HttpResponseMessage dataResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?period=6h&name=Latency" ) )) {
            using JsonDocument payload = JsonDocument.Parse ( await dataResponse.Content.ReadAsStringAsync () );
            JsonElement meter = payload.RootElement.EnumerateArray ().Single ();
            JsonElement [] readings = meter.GetProperty ( "readings" ).EnumerateArray ().ToArray ();

            Assert.AreEqual ( "Average", meter.GetProperty ( "aggregation" ).GetString () );
            Assert.AreEqual ( 500, meter.GetProperty ( "axis" ).GetProperty ( "maximum" ).GetDouble () );
            Assert.AreEqual ( "20", meter.GetProperty ( "series" ) [ 0 ].GetProperty ( "summaryText" ).GetString (), "Without a format, values are written as plain numbers." );
            Assert.AreEqual ( JsonValueKind.Null, readings [ 0 ].GetProperty ( "texts" ) [ 0 ].ValueKind );
            Assert.AreEqual ( 20, meter.GetProperty ( "series" ) [ 0 ].GetProperty ( "summary" ).GetDouble () );
            Assert.AreEqual ( 20, readings [ ^1 ].GetProperty ( "values" ) [ 0 ].GetDouble () );
            Assert.AreEqual ( JsonValueKind.Null, readings [ 0 ].GetProperty ( "values" ) [ 0 ].ValueKind, "A reading without values has no average." );
        }
    }

    [DataTestMethod]
    [DataRow ( 8 )]
    [DataRow ( 9 )]
    public async Task UseMonitoring_ChartFiltersZeroSeriesOnlyAboveEight ( int seriesCount ) {
        int port = GetFreePort ();
        string [] names = Enumerable.Range ( 1, seriesCount ).Select ( index => $"Series {index}" ).ToArray ();
        var meter = new Meter { Series = names };
        meter.Increment ( names [ 0 ], 3 );
        meter.Increment ( names [ 1 ], 1 );

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Test", meter ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using HttpResponseMessage response = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?view=chart" ) );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        using JsonDocument payload = JsonDocument.Parse ( await response.Content.ReadAsStringAsync () );
        JsonElement result = payload.RootElement.EnumerateArray ().Single ();
        string? [] actualNames = result.GetProperty ( "series" ).EnumerateArray ()
            .Select ( series => series.GetProperty ( "name" ).GetString () )
            .ToArray ();
        string [] expectedNames = seriesCount > 8
            ? names [ ..2 ]
            : [ ..names [ ..5 ], "Others" ];

        CollectionAssert.AreEqual ( expectedNames, actualNames );
        if (seriesCount == 8) {
            Assert.AreEqual ( 0, result.GetProperty ( "series" ) [ 5 ].GetProperty ( "summary" ).GetDouble () );
        }
        foreach (JsonElement reading in result.GetProperty ( "readings" ).EnumerateArray ()) {
            Assert.AreEqual ( expectedNames.Length, reading.GetProperty ( "values" ).GetArrayLength () );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_ChartKeepsZeroSummaryWithNonzeroReadings () {
        int port = GetFreePort ();
        DateTime now = DateTime.Now;
        string [] names = Enumerable.Range ( 1, 9 ).Select ( index => $"Series {index}" ).ToArray ();
        var meter = new Meter { Series = names };
        var store = new MemoryMonitoringStore ( new MonitoringSnapshot ( now, [], [
            new MeterSnapshot ( "Test", [
                new MeterBucketSnapshot ( now.AddMinutes ( -5 ).Ticks / TimeSpan.TicksPerSecond, 4, names [ 0 ] ),
                new MeterBucketSnapshot ( now.AddMinutes ( -2 ).Ticks / TimeSpan.TicksPerSecond, -4, names [ 0 ] )
            ] )
        ], [] ) );

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.Store = store;
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Test", meter ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using HttpResponseMessage response = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?view=chart" ) );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        using JsonDocument payload = JsonDocument.Parse ( await response.Content.ReadAsStringAsync () );
        JsonElement result = payload.RootElement.EnumerateArray ().Single ();
        JsonElement [] series = result.GetProperty ( "series" ).EnumerateArray ().ToArray ();
        JsonElement [] readings = result.GetProperty ( "readings" ).EnumerateArray ().ToArray ();

        Assert.AreEqual ( 1, series.Length );
        Assert.AreEqual ( names [ 0 ], series [ 0 ].GetProperty ( "name" ).GetString () );
        Assert.AreEqual ( 0, series [ 0 ].GetProperty ( "summary" ).GetDouble () );
        Assert.IsTrue ( readings.Any ( reading => reading.GetProperty ( "values" ) [ 0 ].GetDouble () == 4 ) );
        Assert.IsTrue ( readings.Any ( reading => reading.GetProperty ( "values" ) [ 0 ].GetDouble () == -4 ) );
    }

    [TestMethod]
    public async Task UseMonitoring_ChartRanksAndCombinesSeriesWithoutChangingDefaultResponse () {
        int port = GetFreePort ();
        string [] names = [ "First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Zero A", "Zero B" ];
        double [] amounts = [ 6, 10, 6, 9, 8, 7, 6 ];
        var meter = new Meter {
            Series = names,
            Axis = new MeterAxis { Format = value => FormattableString.Invariant ( $"{value:0.##} req" ) }
        };
        for (int index = 0; index < amounts.Length; index++) {
            meter.Increment ( names [ index ], amounts [ index ] );
        }

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Test", meter ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using HttpResponseMessage originalResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data" ) );
        Assert.AreEqual ( HttpStatusCode.OK, originalResponse.StatusCode );
        using JsonDocument originalPayload = JsonDocument.Parse ( await originalResponse.Content.ReadAsStringAsync () );
        JsonElement original = originalPayload.RootElement.EnumerateArray ().Single ();
        JsonElement [] originalSeries = original.GetProperty ( "series" ).EnumerateArray ().ToArray ();
        JsonElement [] originalReadings = original.GetProperty ( "readings" ).EnumerateArray ().ToArray ();
        CollectionAssert.AreEqual ( names, originalSeries.Select ( series => series.GetProperty ( "name" ).GetString () ).ToArray () );
        foreach (JsonElement reading in originalReadings) {
            Assert.AreEqual ( names.Length, reading.GetProperty ( "values" ).GetArrayLength () );
        }

        using HttpResponseMessage chartResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?view=chart" ) );
        Assert.AreEqual ( HttpStatusCode.OK, chartResponse.StatusCode );
        using JsonDocument chartPayload = JsonDocument.Parse ( await chartResponse.Content.ReadAsStringAsync () );
        JsonElement chart = chartPayload.RootElement.EnumerateArray ().Single ();
        JsonElement [] chartSeries = chart.GetProperty ( "series" ).EnumerateArray ().ToArray ();
        JsonElement [] chartReadings = chart.GetProperty ( "readings" ).EnumerateArray ().ToArray ();

        CollectionAssert.AreEqual (
            new [] { "Second", "Fourth", "Fifth", "Sixth", "First", "Others" },
            chartSeries.Select ( series => series.GetProperty ( "name" ).GetString () ).ToArray () );
        CollectionAssert.AreEqual (
            new double [] { 10, 9, 8, 7, 6, 12 },
            chartSeries.Select ( series => series.GetProperty ( "summary" ).GetDouble () ).ToArray () );
        Assert.AreEqual ( "12 req", chartSeries [ 5 ].GetProperty ( "summaryText" ).GetString () );
        Assert.IsTrue ( chart.GetProperty ( "axis" ).GetProperty ( "maximum" ).GetDouble () >= 12 );
        Assert.AreEqual ( originalReadings.Length, chartReadings.Length );

        int [] selectedIndexes = [ 1, 3, 4, 5, 0 ];
        for (int row = 0; row < chartReadings.Length; row++) {
            JsonElement originalValues = originalReadings [ row ].GetProperty ( "values" );
            JsonElement chartValues = chartReadings [ row ].GetProperty ( "values" );
            JsonElement chartTexts = chartReadings [ row ].GetProperty ( "texts" );
            Assert.AreEqual ( 6, chartValues.GetArrayLength () );
            Assert.AreEqual ( 6, chartTexts.GetArrayLength () );
            for (int index = 0; index < 5; index++) {
                Assert.AreEqual ( originalValues [ selectedIndexes [ index ] ].GetDouble (), chartValues [ index ].GetDouble () );
            }
            double others = originalValues [ 2 ].GetDouble () + originalValues [ 6 ].GetDouble ();
            Assert.AreEqual ( others, chartValues [ 5 ].GetDouble () );
            Assert.AreEqual ( FormattableString.Invariant ( $"{others:0.##} req" ), chartTexts [ 5 ].GetString () );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_ChartKeepsEmptyNonSumOthersAsNull () {
        int port = GetFreePort ();
        string [] names = Enumerable.Range ( 1, 7 ).Select ( index => $"Series {index}" ).ToArray ();
        var meter = new Meter { Series = names, Aggregation = MeterAggregation.Average };
        for (int index = 0; index < names.Length; index++) {
            meter.Increment ( names [ index ], 7 - index );
        }

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.CaptureMeter ( new MonitoringDefinition<Meter> ( "Test", meter ) );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using HttpResponseMessage response = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters/data?view=chart" ) );
        Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        using JsonDocument payload = JsonDocument.Parse ( await response.Content.ReadAsStringAsync () );
        JsonElement result = payload.RootElement.EnumerateArray ().Single ();
        JsonElement [] series = result.GetProperty ( "series" ).EnumerateArray ().ToArray ();
        JsonElement [] readings = result.GetProperty ( "readings" ).EnumerateArray ().ToArray ();

        Assert.AreEqual ( "Others", series [ 5 ].GetProperty ( "name" ).GetString () );
        Assert.AreEqual ( 3, series [ 5 ].GetProperty ( "summary" ).GetDouble () );
        Assert.AreEqual ( JsonValueKind.Null, readings [ 0 ].GetProperty ( "values" ) [ 5 ].ValueKind );
        Assert.AreEqual ( JsonValueKind.Null, readings [ 0 ].GetProperty ( "texts" ) [ 5 ].ValueKind );
        Assert.AreEqual ( 3, readings [ ^1 ].GetProperty ( "values" ) [ 5 ].GetDouble () );
    }

    [TestMethod]
    public async Task UseMonitoring_RunsRequestHandlersOnMonitoringEndpointsAfterAuthentication () {
        int port = GetFreePort ();
        var handler = new RecordingRequestHandler ();

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.RequestHandlers.Add ( handler );
            } )
            .UseRouter ( router => router.MapGet ( "/success", _ => new HttpResponse ( 200 ) ) )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using (HttpResponseMessage unauthorizedResponse = await client.GetAsync ( "/monitoring/" ))
            Assert.AreEqual ( HttpStatusCode.Unauthorized, unauthorizedResponse.StatusCode );

        using (HttpResponseMessage applicationResponse = await client.GetAsync ( "/success" ))
            Assert.AreEqual ( HttpStatusCode.OK, applicationResponse.StatusCode );

        Assert.AreEqual ( 0, handler.Paths.Count, "Handlers must not run for unauthenticated requests or application routes." );

        foreach (string path in new [] { "/monitoring/", "/monitoring/health/data", "/monitoring/errors" }) {
            using HttpResponseMessage response = await client.SendAsync ( CreateAuthorizedRequest ( path ) );
            Assert.AreEqual ( HttpStatusCode.OK, response.StatusCode );
        }

        CollectionAssert.AreEqual ( new [] { "/monitoring/", "/monitoring/health/data", "/monitoring/errors" }, handler.Paths );

        handler.Response = new HttpResponse ( 403 );

        using (HttpResponseMessage blockedResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/meters" ) ))
            Assert.AreEqual ( HttpStatusCode.Forbidden, blockedResponse.StatusCode );
    }

    sealed class RecordingRequestHandler : IRequestHandler {

        public List<string> Paths { get; } = new ();

        public HttpResponse? Response { get; set; }

        public RequestHandlerExecutionMode ExecutionMode { get; init; } = RequestHandlerExecutionMode.BeforeResponse;

        public HttpResponse? Execute ( HttpRequest request, HttpContext context ) {
            Paths.Add ( request.Path );
            return Response;
        }
    }

    sealed class MemoryMonitoringStore ( MonitoringSnapshot snapshot ) : IMonitoringStore {

        MonitoringSnapshot snapshot = snapshot;

        public Task SaveAsync ( MonitoringSnapshot snapshot, CancellationToken cancellationToken = default ) {
            this.snapshot = snapshot;
            return Task.CompletedTask;
        }

        public Task<MonitoringSnapshot?> LoadAsync ( CancellationToken cancellationToken = default ) {
            return Task.FromResult<MonitoringSnapshot?> ( snapshot );
        }
    }

    [TestMethod]
    public async Task UseMonitoring_AuthenticationHandlerReplacesBasicAuthentication () {
        int port = GetFreePort ();

        using var server = CreateBuilder ( port )
            .UseMonitoring ( "/monitoring", monitor => {
                monitor.CredentialValidator = _ => ValueTask.FromResult ( true );
                monitor.AuthenticationHandler = RequestHandler.Create ( ( request, _ ) =>
                    request.Headers [ "X-Monitoring-Session" ] == "ok"
                        ? null
                        : new HttpResponse ( 303 ) { Headers = new () { Location = "/login" } } );
            } )
            .Build ();

        server.Start ( verbose: false, preventHault: false );

        using var client = new HttpClient ( new HttpClientHandler { AllowAutoRedirect = false } ) {
            BaseAddress = new Uri ( $"http://127.0.0.1:{port}/" ),
            Timeout = TimeSpan.FromSeconds ( 3 )
        };

        using (HttpResponseMessage deniedResponse = await client.SendAsync ( CreateAuthorizedRequest ( "/monitoring/" ) )) {
            Assert.AreEqual ( HttpStatusCode.SeeOther, deniedResponse.StatusCode, "Basic credentials must not satisfy a custom handler." );
            Assert.AreEqual ( "/login", deniedResponse.Headers.Location?.OriginalString );
        }

        using var allowedRequest = new HttpRequestMessage ( HttpMethod.Get, "/monitoring/" );
        allowedRequest.Headers.Add ( "X-Monitoring-Session", "ok" );
        using (HttpResponseMessage allowedResponse = await client.SendAsync ( allowedRequest )) {
            Assert.AreEqual ( HttpStatusCode.OK, allowedResponse.StatusCode );
        }
    }

    sealed class TestApplicationMonitor : ApplicationMonitor;
}
