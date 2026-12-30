using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Sisk.Core.Http;
using TinyComponents;

namespace Sisk.Monitoring;

/// <summary>
/// Collects the exceptions shown in the errors page of the monitoring dashboard, grouping them into issues by
/// exception type and location.
/// </summary>
public abstract class MonitoringErrorConsole {
    const int MaxIssues = 200;
    const int MaxOccurrences = 5;
    const int MaxDetailsLength = 32_000;

    readonly Dictionary<string, Issue> issues = new ( StringComparer.Ordinal );
    readonly object sync = new ();
    long version;

    /// <summary>
    /// Gets or sets how long an issue can go without new incidents before it is resolved automatically.
    /// Set to <see langword="null"/> to keep issues unresolved until the user resolves them.
    /// </summary>
    public TimeSpan? ArchiveIssuesAfter { get; set; } = TimeSpan.FromDays ( 7 );

    internal long Version {
        get {
            lock (sync) {
                return version;
            }
        }
    }

    /// <summary>
    /// Called for every exception reported to this console. Override it to attach custom sections or to change
    /// where the exception is reported, calling <see cref="WriteException"/> to record it.
    /// </summary>
    /// <param name="exception">The reported exception.</param>
    /// <param name="context">The HTTP context in which the exception was raised, if any.</param>
    protected virtual void OnException ( Exception exception, HttpContext? context ) {
        WriteException ( new MonitoringIssueContext ( exception, context ) );
    }

    /// <summary>
    /// Reports an exception caught by the application, such as one raised by a background job.
    /// </summary>
    /// <param name="exception">The exception to report.</param>
    /// <param name="context">The related HTTP context. When omitted, the context of the current request is used, if any.</param>
    /// <returns><see langword="true"/> when the exception was recorded; otherwise, <see langword="false"/>.</returns>
    public bool TryInformException ( Exception exception, HttpContext? context = null ) {
        try {
            OnException ( exception, context ?? HttpContext.GetCurrentContext () );
            return true;
        }
        catch {
            return false;
        }
    }

    /// <summary>
    /// Records an incident, creating its issue or reopening it when it was resolved.
    /// </summary>
    /// <param name="context">The exception and the details to store with the incident.</param>
    protected void WriteException ( MonitoringIssueContext context ) => RecordException ( context );

    /// <summary>
    /// Records an incident immediately and returns an action that refreshes its logs without recording another incident.
    /// </summary>
    protected Action WriteExceptionWithLogRefresh ( MonitoringIssueContext context ) {
        var (id, occurrence, logIndex) = RecordException ( context );
        return () => {
            if (context.GetLogSection () is not { } logSection)
                return;

            var section = SnapshotSection ( logSection );
            lock (sync) {
                if (!issues.TryGetValue ( id, out Issue? issue ))
                    return;

                int index = issue.Occurrences.FindIndex ( item => ReferenceEquals ( item, occurrence ) );
                if (index < 0)
                    return;

                MonitoringIssueSectionSnapshot [] sections = logIndex < occurrence.Sections.Length
                    ? [ .. occurrence.Sections [ ..logIndex ], section ]
                    : [ .. occurrence.Sections, section ];
                issue.Occurrences [ index ] = occurrence with { Sections = sections };
                version++;
            }
        };
    }

    static MonitoringIssueSectionSnapshot SnapshotSection ( MonitoringErrorSection section ) =>
        new ( section.Title, section.Contents.ToString () ?? string.Empty );

    (string Id, MonitoringIssueOccurrenceSnapshot Occurrence, int LogIndex) RecordException ( MonitoringIssueContext context ) {
        ArgumentNullException.ThrowIfNull ( context );

        DateTime now = DateTime.Now;
        Exception exception = context.Exception;
        string type = exception.GetType ().FullName ?? exception.GetType ().Name;
        string? request = context.HttpContext is { } httpContext
            ? $"{httpContext.Request.Method.Method} {httpContext.MatchedRoute?.Path ?? httpContext.Request.Path}"
            : null;

        string? throwSite = exception.StackTrace?.Split ( '\n', 2 ) [ 0 ].Trim ();
        if (throwSite is not null) {
            int fileIndex = throwSite.IndexOf ( " in ", StringComparison.Ordinal );
            throwSite = throwSite [ (throwSite.StartsWith ( "at ", StringComparison.Ordinal ) ? 3 : 0)..(fileIndex < 0 ? throwSite.Length : fileIndex) ];
        }

        string location = context.Location
            ?? request
            ?? (string.IsNullOrEmpty ( throwSite ) ? null : throwSite)
            ?? "Unknown location";

        string id = Convert.ToHexString ( SHA256.HashData ( Encoding.UTF8.GetBytes ( $"{type}\n{location}" ) ), 0, 8 ).ToLowerInvariant ();
        string details = exception.ToString ();

        var sections = context.GetSectionsWithoutLogs ().Select ( SnapshotSection ).ToList ();
        int logIndex = sections.Count;
        if (context.GetLogSection () is { } logs)
            sections.Add ( SnapshotSection ( logs ) );

        var occurrence = new MonitoringIssueOccurrenceSnapshot (
            Timestamp: now,
            Message: exception.Message,
            Details: details.Length > MaxDetailsLength ? details [ ..MaxDetailsLength ] : details,
            Request: request,
            Sections: [ .. sections ] );

        lock (sync) {
            SweepIssues ( now );

            if (!issues.TryGetValue ( id, out Issue? issue )) {
                if (issues.Count >= MaxIssues) {
                    issues.Remove ( issues.Values
                        .OrderBy ( item => item.Resolved ? 0 : 1 )
                        .ThenBy ( item => item.LastSeen )
                        .First ().Id );
                }

                issue = new Issue ( id, type, location, now );
                issues.Add ( id, issue );
            }

            long hour = now.Ticks / TimeSpan.TicksPerHour;

            issue.LastSeen = now;
            issue.Count++;
            issue.Resolved = false;
            issue.Trend [ hour ] = issue.Trend.GetValueOrDefault ( hour ) + 1;
            issue.Occurrences.Insert ( 0, occurrence );

            if (issue.Occurrences.Count > MaxOccurrences)
                issue.Occurrences.RemoveAt ( MaxOccurrences );

            version++;
        }

        return (id, occurrence, logIndex);
    }

    internal void Resolve ( string id ) {
        lock (sync) {
            if (issues.TryGetValue ( id, out Issue? issue ) && !issue.Resolved) {
                issue.Resolved = true;
                version++;
            }
        }
    }

    internal MonitoringIssueSnapshot [] ExportState () {
        DateTime now = DateTime.Now;

        lock (sync) {
            SweepIssues ( now );

            return issues.Values
                .Select ( issue => new MonitoringIssueSnapshot (
                    issue.Id,
                    issue.Type,
                    issue.Location,
                    issue.FirstSeen,
                    issue.LastSeen,
                    issue.Count,
                    issue.Resolved,
                    issue.Trend
                        .OrderBy ( item => item.Key )
                        .Select ( item => new MonitoringIssueTrendSnapshot ( new DateTime ( item.Key * TimeSpan.TicksPerHour ), item.Value ) )
                        .ToArray (),
                    issue.Occurrences.ToArray () ) )
                .ToArray ();
        }
    }

    internal void ImportState ( MonitoringIssueSnapshot [] snapshots ) {
        lock (sync) {
            issues.Clear ();

            foreach (var snapshot in snapshots) {
                if (snapshot is not { Id: not null, Type: not null, Location: not null })
                    continue;

                var issue = new Issue ( snapshot.Id, snapshot.Type, snapshot.Location, snapshot.FirstSeen ) {
                    LastSeen = snapshot.LastSeen,
                    Count = snapshot.Count,
                    Resolved = snapshot.Resolved
                };

                foreach (var reading in snapshot.Trend ?? []) {
                    issue.Trend [ reading.Hour.Ticks / TimeSpan.TicksPerHour ] = reading.Count;
                }

                issue.Occurrences.AddRange ( snapshot.Occurrences ?? [] );
                issues [ snapshot.Id ] = issue;
            }

            version++;
        }
    }

    void SweepIssues ( DateTime now ) {
        long oldestHour = (now.Ticks / TimeSpan.TicksPerHour) - 23;

        foreach (var issue in issues.Values) {
            foreach (long hour in issue.Trend.Keys) {
                if (hour < oldestHour)
                    issue.Trend.Remove ( hour );
            }

            if (!issue.Resolved && ArchiveIssuesAfter is { } archiveAfter && issue.LastSeen + archiveAfter <= now) {
                issue.Resolved = true;
                version++;
            }
        }
    }

    sealed class Issue ( string id, string type, string location, DateTime firstSeen ) {
        public readonly string Id = id;
        public readonly string Type = type;
        public readonly string Location = location;
        public readonly DateTime FirstSeen = firstSeen;
        public readonly Dictionary<long, long> Trend = new ();
        public readonly List<MonitoringIssueOccurrenceSnapshot> Occurrences = new ();
        public DateTime LastSeen = firstSeen;
        public long Count;
        public bool Resolved;
    }
}

internal sealed class DefaultMonitoringErrorConsole : MonitoringErrorConsole {
}

/// <summary>
/// Describes an incident to be recorded by a <see cref="MonitoringErrorConsole"/>.
/// </summary>
public sealed class MonitoringIssueContext {

    private MonitoringErrorSection [] _sections;
    static readonly ConditionalWeakTable<HttpContext, RequestDiagnostics> _requestDiagnostics = new ();
    readonly static AsyncLocal<ConcurrentBag<MonitoringIssueContextMetadata>> _metadata = new ();
    readonly static AsyncLocal<ConcurrentQueue<MonitoringIssueContextLog>> _logs = new ();

    /// <summary>
    /// Adds a metadata entry to the current execution context for display in the Metadata section of an incident.
    /// </summary>
    /// <param name="key">The name shown for the entry. Use a unique key within the current execution context.</param>
    /// <param name="value">The value to display. It is converted to text when <see cref="Sections"/> is read;
    /// <see langword="null"/> is displayed as an empty value.</param>
    /// <param name="description">An optional description. It is not displayed in the dashboard.</param>
    public static void AppendErrorMetadata ( string key, object? value, string? description = null ) {

        var entry = new MonitoringIssueContextMetadata ( key, value, description );
        if (Sisk.Core.Http.HttpContext.GetCurrentContext () is { } requestContext) {
            _requestDiagnostics.GetValue ( requestContext, static _ => new RequestDiagnostics () ).Metadata.Add ( entry );
            return;
        }

        lock (_metadata)
            _metadata.Value ??= new ConcurrentBag<MonitoringIssueContextMetadata> ();

        _metadata.Value.Add ( entry );
    }

    /// <summary>
    /// Adds a timestamped log entry to the current execution context for display in the Logs section of an incident.
    /// </summary>
    /// <param name="message">The log message to display.</param>
    /// <param name="level">The level shown next to the message. Defaults to <see cref="MonitoringIssueContextLogLevel.Info"/>.</param>
    public static void AppendErrorLog ( string message, MonitoringIssueContextLogLevel level = MonitoringIssueContextLogLevel.Info ) {

        var entry = new MonitoringIssueContextLog ( DateTime.UtcNow, level, message );
        if (Sisk.Core.Http.HttpContext.GetCurrentContext () is { } requestContext) {
            _requestDiagnostics.GetValue ( requestContext, static _ => new RequestDiagnostics () ).Logs.Enqueue ( entry );
            return;
        }

        lock (_logs)
            _logs.Value ??= new ConcurrentQueue<MonitoringIssueContextLog> ();

        _logs.Value.Enqueue ( entry );
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MonitoringIssueContext"/> class.
    /// </summary>
    /// <param name="exception">The exception that caused the incident.</param>
    /// <param name="httpContext">The HTTP context in which the exception was raised, if any.</param>
    /// <param name="sections">Custom sections displayed with the incident.</param>
    public MonitoringIssueContext ( Exception exception, HttpContext? httpContext = null, params MonitoringErrorSection [] sections ) {
        ArgumentNullException.ThrowIfNull ( exception );
        ArgumentNullException.ThrowIfNull ( sections );

        Exception = exception;
        HttpContext = httpContext;
        _sections = sections;
    }

    /// <summary>
    /// Gets the exception that caused the incident.
    /// </summary>
    public Exception Exception { get; }

    /// <summary>
    /// Gets the HTTP context in which the exception was raised, if any.
    /// </summary>
    public HttpContext? HttpContext { get; }

    /// <summary>
    /// Gets or sets where the incident happened. Incidents of the same exception type and location belong to the
    /// same issue. When <see langword="null"/>, the method and route of the request are used, or the method that
    /// threw the exception when there is no request.
    /// </summary>
    public string? Location { get; set; }

    /// <summary>
    /// Gets the custom sections supplied at construction, followed by any Metadata and Logs sections from the HTTP
    /// request, or from the current execution context outside HTTP. Logs are displayed in chronological order.
    /// </summary>
    /// <remarks>
    /// Each read returns a new list. Adding or removing sections from that list does not affect subsequent reads.
    /// </remarks>
    /// <exception cref="ArgumentException">More than one metadata entry has the same key.</exception>
    public IList<MonitoringErrorSection> Sections {

        get {
            var sections = GetSectionsWithoutLogs ();
            if (GetLogSection () is { } logs)
                sections.Add ( logs );
            return sections;
        }
    }

    internal List<MonitoringErrorSection> GetSectionsWithoutLogs () {
        List<MonitoringErrorSection> sections = [ .. _sections ];
        var requestContext = HttpContext ?? Sisk.Core.Http.HttpContext.GetCurrentContext ();
        var metadata = requestContext is null ? _metadata.Value
            : _requestDiagnostics.TryGetValue ( requestContext, out var diagnostics ) ? diagnostics.Metadata : null;
        if (metadata is { IsEmpty: false }) {
            sections.Add ( MonitoringErrorSection.Create ( "Metadata",
                metadata.ToDictionary ( s => s.Key, s => s.Value?.ToString () ) ) );
        }
        return sections;
    }

    internal MonitoringErrorSection? GetLogSection () {
        var requestContext = HttpContext ?? Sisk.Core.Http.HttpContext.GetCurrentContext ();
        var logs = requestContext is null ? _logs.Value
            : _requestDiagnostics.TryGetValue ( requestContext, out var diagnostics ) ? diagnostics.Logs : null;
        if (logs is not { IsEmpty: false })
            return null;

        return MonitoringErrorSection.Create ( "Logs", wrapper => {
            wrapper.ClassList.Add ( "http-table-wrapper" );
            wrapper += new HtmlElement ( "table", table => {
                table.ClassList.Add ( "http-table" );
                table.ClassList.Add ( "issue-logs-table" );
                foreach (var log in logs) {
                    table += new HtmlElement ( "tr", row => {
                        row += new HtmlElement ( "td", log.Timestamp.ToString ( "yyyy-MM-dd HH:mm:ss.fff 'UTC'", System.Globalization.CultureInfo.InvariantCulture ) );
                        row += new HtmlElement ( "td", log.Level switch {
                            MonitoringIssueContextLogLevel.Info => HtmlElement.Create ( "span.badge-info" ).WithContent ( "Info" ),
                            MonitoringIssueContextLogLevel.Warn => HtmlElement.Create ( "span.badge-warn" ).WithContent ( "Warn" ),
                            MonitoringIssueContextLogLevel.Error => HtmlElement.Create ( "span.badge-error" ).WithContent ( "Error" ),
                            MonitoringIssueContextLogLevel.Debug => HtmlElement.Create ( "span.badge-debug" ).WithContent ( "Debug" ),
                            _ => HtmlElement.Create ( "span.badge-unknown" ).WithContent ( log.Level.ToString () )
                        } );
                        row += new HtmlElement ( "td", HtmlElement.Create ( ".monospaced" ).WithContent ( log.Information ) );
                    } );
                }
            } );
        } );
    }

    sealed class RequestDiagnostics {
        public ConcurrentBag<MonitoringIssueContextMetadata> Metadata { get; } = new ();
        public ConcurrentQueue<MonitoringIssueContextLog> Logs { get; } = new ();
    }

    record struct MonitoringIssueContextMetadata ( string Key, object? Value, string? Description );
    record struct MonitoringIssueContextLog ( DateTime Timestamp, MonitoringIssueContextLogLevel Level, string Information );
}

/// <summary>
/// Specifies the label shown for a log entry in an incident's Logs section.
/// </summary>
public enum MonitoringIssueContextLogLevel {
    /// <summary>An informational message about normal operation.</summary>
    Info,

    /// <summary>A warning about an unexpected condition that did not cause a failure.</summary>
    Warn,

    /// <summary>An error describing a failure.</summary>
    Error,

    /// <summary>A diagnostic message intended for debugging.</summary>
    Debug
}

/// <summary>
/// Represents a custom block of content displayed with an incident in the errors page.
/// </summary>
public sealed class MonitoringErrorSection {

    /// <summary>
    /// Initializes a new instance of the <see cref="MonitoringErrorSection"/> class.
    /// </summary>
    /// <param name="title">The title of the section.</param>
    /// <param name="contents">The contents of the section.</param>
    public MonitoringErrorSection ( string title, HtmlElement contents ) {
        ArgumentNullException.ThrowIfNull ( title );
        ArgumentNullException.ThrowIfNull ( contents );

        Title = title;
        Contents = contents;
    }

    /// <summary>
    /// Gets or sets the title of the section.
    /// </summary>
    public string Title { get; set; }

    /// <summary>
    /// Gets or sets the contents of the section. They are rendered when the incident is recorded.
    /// </summary>
    public HtmlElement Contents { get; set; }

    /// <summary>
    /// Creates a section whose contents are built by the specified action.
    /// </summary>
    /// <param name="title">The title of the section.</param>
    /// <param name="builder">The action that fills the element holding the contents.</param>
    /// <returns>The created section.</returns>
    public static MonitoringErrorSection Create ( string title, Action<HtmlElement> builder ) {
        return new MonitoringErrorSection ( title, new HtmlElement ( "div", builder ) );
    }

    /// <summary>
    /// Creates a section that displays a table of names and values.
    /// </summary>
    /// <param name="title">The title of the section.</param>
    /// <param name="values">The names and values to display.</param>
    /// <returns>The created section.</returns>
    public static MonitoringErrorSection Create ( string title, IEnumerable<KeyValuePair<string, string?>> values ) {
        return Create ( title, wrapper => {
            wrapper.ClassList.Add ( "http-table-wrapper" );

            wrapper += new HtmlElement ( "table", table => {
                table.ClassList.Add ( "http-table" );

                foreach (var (name, value) in values) {
                    table += new HtmlElement ( "tr", row => {
                        row += new HtmlElement ( "td", name );
                        row += new HtmlElement ( "td", value ?? string.Empty );
                    } );
                }
            } );
        } );
    }
}
