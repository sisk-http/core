// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   Router.Invoker.cs
// Repository:  https://github.com/sisk-http/core

using System.Collections;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Sisk.Core.Http;

namespace Sisk.Core.Routing;

public partial class Router {

    [MethodImpl ( MethodImplOptions.AggressiveInlining )]
    private bool IsMethodMatching ( in string ogRqMethod, RouteMethod method ) {

        if (method == RouteMethod.Any) {
            return true;
        }

        if (ogRqMethod.Equals ( "GET", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Get );
        }
        else if (ogRqMethod.Equals ( "POST", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Post );
        }
        else if (ogRqMethod.Equals ( "PUT", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Put );
        }
        else if (ogRqMethod.Equals ( "PATCH", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Patch );
        }
        else if (ogRqMethod.Equals ( "OPTIONS", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Options );
        }
        else if (ogRqMethod.Equals ( "HEAD", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Head ) || method.HasFlag ( RouteMethod.Get );
        }
        else if (ogRqMethod.Equals ( "QUERY", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Query );
        }
        else if (ogRqMethod.Equals ( "DELETE", StringComparison.Ordinal )) {
            return method.HasFlag ( RouteMethod.Delete );
        }
        else {
            return method.HasFlag ( RouteMethod.Any );
        }
    }

    // Builds the RFC 9110 Allow value from the union of the RouteMethod flags of every
    // route whose path matched. HEAD is included when a route accepts GET, mirroring
    // IsMethodMatching; RouteMethod.Any already contains every known flag, so unknown
    // methods (e.g. PROPFIND) never appear in the header.
    private static string BuildAllowHeaderValue ( RouteMethod allowedMethods ) {
        StringBuilder builder = new ();

        void Append ( RouteMethod method, string name ) {
            if (!allowedMethods.HasFlag ( method ))
                return;

            if (builder.Length > 0)
                builder.Append ( ", " );

            builder.Append ( name );
        }

        Append ( RouteMethod.Get, "GET" );
        Append ( RouteMethod.Post, "POST" );
        Append ( RouteMethod.Put, "PUT" );
        Append ( RouteMethod.Patch, "PATCH" );
        Append ( RouteMethod.Delete, "DELETE" );
        Append ( RouteMethod.Head, "HEAD" );
        Append ( RouteMethod.Options, "OPTIONS" );
        Append ( RouteMethod.Query, "QUERY" );

        return builder.ToString ();
    }

    private static void ApplyAllowHeader ( HttpResponse? response, RouteMethod allowedMethods ) {
        if (response is null || allowedMethods == (RouteMethod) 0)
            return;

        // A custom error handler may set Allow explicitly (in Headers or in the
        // content headers); never overwrite it.
        if (response.GetHeaderValue ( HttpKnownHeaderNames.Allow ) is not null)
            return;

        response.Headers.Allow = BuildAllowHeaderValue ( allowedMethods );
    }

    internal bool InvokeRequestHandlerGroup ( RequestHandlerExecutionMode mode, ReadOnlySpan<IRequestHandler> baseLists, ReadOnlySpan<IRequestHandler> bypassList, HttpRequest request, HttpContext context, out HttpResponse? result, out Exception? exception ) {
        for (int i = 0; i < baseLists.Length; i++) {
            var rh = baseLists [ i ];

            bool isLegacyBeforeResponseHandler =
                rh.ExecutionMode == 0 &&
                mode == RequestHandlerExecutionMode.BeforeResponse;

            if (rh.ExecutionMode.HasFlag ( mode ) || isLegacyBeforeResponseHandler) {
                HttpResponse? response = InvokeHandler ( rh, request, context, bypassList, out exception );
                if (response is not null) {
                    result = response;
                    return true;
                }
            }
        }
        result = null;
        exception = null;
        return false;
    }

    internal HttpResponse? InvokeHandler ( IRequestHandler handler, HttpRequest request, HttpContext context, ReadOnlySpan<IRequestHandler> bypass, out Exception? exception ) {
        for (int i = 0; i < bypass.Length; i++) {
            if (ReferenceEquals ( handler, bypass [ i ] )) {
                exception = null;
                return null;
            }
        }

        HttpResponse? result = null;
        exception = null;
        try {
            result = handler.Execute ( request, context );
        }
        catch (Exception ex) {
            exception = ex;
            if (parentServer!.ServerConfiguration.ThrowExceptions == false && CallbackErrorHandler is not null) {
                result = CallbackErrorHandler ( ex, context );
            }
            else
                throw;
        }

        return result;
    }

    [MethodImpl ( MethodImplOptions.AggressiveOptimization )]
    internal RouterExecutionResult Execute ( HttpContext context ) {
        // the line below ensures that _routesList will not be modified in this method
        if (parentServer is null)
            throw new InvalidOperationException ( SR.Router_NotBinded );

        HttpRequest request = context.Request;
        HttpServerConfiguration currentConfig = parentServer!.ServerConfiguration;

        Route? matchedRoute = null;
        Route? optionsCandidateRoute = null;
        RouteMatch? selectedMatch = null;
        RouteMethod allowedMethods = (RouteMethod) 0;
        RouteMatchResult matchResult = RouteMatchResult.NotMatched;
        Exception? handledException = null;

        // IsReadOnly ensures that no route will be added or removed from the list during the
        // span iteration
        // 
        Span<Route> rspan = CollectionsMarshal.AsSpan ( _routesList );
        ref Route rPointer = ref MemoryMarshal.GetReference ( rspan );
        for (int i = 0; i < rspan.Length; i++) {
            ref Route route = ref Unsafe.Add ( ref rPointer, i );

            // 2026-12-28: a later catch-all must not take HEAD away from a specific GET.
            bool explicitHead = route.Method != RouteMethod.Any && route.Method.HasFlag ( RouteMethod.Head );
            if (matchedRoute is not null && !explicitHead)
                continue;

            string reqUrlTest = request.Path;
            RouteMatch pathTest = route.Match ( reqUrlTest, this );

            if (!pathTest.Success) {
                continue;
            }

            matchResult = RouteMatchResult.PathMatched;

            // Accumulate every method accepted by a path-matching route so the 405 and
            // synthetic OPTIONS responses can advertise Allow. HEAD is accepted by GET
            // routes, mirroring IsMethodMatching.
            allowedMethods |= route.Method;
            if (route.Method.HasFlag ( RouteMethod.Get )) {
                allowedMethods |= RouteMethod.Head;
            }

            if (!IsMethodMatching ( request.Method.Method, route.Method )) {
                if (request.Method == HttpMethod.Options) {
                    optionsCandidateRoute ??= route;
                }
                continue;
            }

            matchedRoute = route;
            selectedMatch = pathTest;
            if (request.Method != HttpMethod.Head || explicitHead)
                break;
        }

        if (selectedMatch is not null) {
            matchResult = RouteMatchResult.FullyMatched;
            if (selectedMatch.Parameters is { } parameters) {
                var keys = parameters.Keys;

                for (int j = 0; j < keys.Count; j++) {
                    string? name = keys [ j ];
                    if (string.IsNullOrEmpty ( name ))
                        continue;

                    string? value = parameters [ name ];
                    if (string.IsNullOrEmpty ( value ))
                        continue;

                    // Route parameters come from the percent-encoded path segment, so decode
                    // with path semantics: a literal '+' stays '+', unlike query-string decoding.
                    string valueDecoded = Uri.UnescapeDataString ( value );
                    request.RouteParameters.SetItemInternal ( name, valueDecoded );
                }

                request.RouteParameters.MakeReadOnly ();
            }
        }

        if (matchResult == RouteMatchResult.PathMatched && optionsCandidateRoute is not null) {
            matchResult = RouteMatchResult.OptionsMatched;
        }

        if (matchResult == RouteMatchResult.NotMatched) {
            if (NotFoundErrorHandler is not null) {
                return new RouterExecutionResult ( NotFoundErrorHandler ( context ), null, matchResult, null );
            }
            else {
                return new RouterExecutionResult ( new HttpResponse ( HttpStatusCode.NotFound ), null, matchResult, null );
            }
        }
        else if (matchResult == RouteMatchResult.OptionsMatched) {
            HttpResponse optionsResponse = new HttpResponse ( HttpStatusCode.OK );
            ApplyAllowHeader ( optionsResponse, allowedMethods );
            return new RouterExecutionResult ( optionsResponse, optionsCandidateRoute, matchResult, null );
        }
        else if (matchResult == RouteMatchResult.PathMatched) {
            context.MatchedRoute = matchedRoute;
            HttpResponse methodNotAllowedResponse;
            if (MethodNotAllowedErrorHandler is not null) {
                methodNotAllowedResponse = MethodNotAllowedErrorHandler ( context );
            }
            else {
                methodNotAllowedResponse = new HttpResponse ( HttpStatusCode.MethodNotAllowed );
            }

            // Only 405 responses must advertise Allow (RFC 9110 §15.5.6); a custom handler
            // returning another status may deliberately not reveal allowed methods.
            if (methodNotAllowedResponse.Status.StatusCode == (int) HttpStatusCode.MethodNotAllowed) {
                ApplyAllowHeader ( methodNotAllowedResponse, allowedMethods );
            }

            return new RouterExecutionResult ( methodNotAllowedResponse, matchedRoute, matchResult, null );
        }
        else if (matchResult == RouteMatchResult.FullyMatched && matchedRoute is not null) {
            context.MatchedRoute = matchedRoute;
            HttpResponse? result = null;

            if (currentConfig.ForceTrailingSlash && matchedRoute.AllowRewrites && !request.Path.EndsWith ( '/' ) && request.Method == HttpMethod.Get) {
                HttpResponse res = new HttpResponse () {
                    Status = HttpStatusInformation.TemporaryRedirect,
                    Headers = new () {
                        Location = $"/{request.Path.TrimStart ( '/' )}/{request.QueryString}"
                    }
                };

                return new RouterExecutionResult ( res, matchedRoute, matchResult, null );
            }

            parentServer?.handler.ContextBagCreated ( context.RequestBag );

            #region Before-response handlers
            if (InvokeRequestHandlerGroup ( RequestHandlerExecutionMode.BeforeResponse, GlobalRequestHandlers, matchedRoute.BypassGlobalRequestHandlers, request, context, out HttpResponse? rhResponse, out Exception? rhException )) {
                return new RouterExecutionResult ( rhResponse, matchedRoute, matchResult, rhException );
            }
            if (InvokeRequestHandlerGroup ( RequestHandlerExecutionMode.BeforeResponse, matchedRoute.RequestHandlers, null, request, context, out rhResponse, out rhException )) {
                return new RouterExecutionResult ( rhResponse, matchedRoute, matchResult, rhException );
            }
            #endregion

            #region Route action

            try {
                context.MatchedRoute = matchedRoute;
                object? actionResult;

                if (matchedRoute._parameterlessRouteAction != null) {
                    actionResult = matchedRoute._parameterlessRouteAction ();
                }
                else if (matchedRoute._singleParamCallback != null) {
                    actionResult = matchedRoute._singleParamCallback ( request );
                }
                else {
                    throw new ArgumentException ( SR.Format ( SR.Router_NoRouteActionDefined, matchedRoute ) );
                }

                if (matchedRoute._isAsyncTask) {
                    if (actionResult is null) {
                        throw new ArgumentException ( SR.Router_Handler_ActionNullValue );
                    }

                    Task<object> actionTask = actionResult is RouteTask routeTask
                        ? routeTask.Inner
                        : Unsafe.As<Task<object>> ( actionResult );

                    actionResult = actionTask.ConfigureAwait ( false ).GetAwaiter ().GetResult ();
                }
                else if (matchedRoute._isAsyncEnumerable) {
                    if (currentConfig.ConvertIAsyncEnumerableIntoEnumerable) {
                        ref IAsyncEnumerable<object> asyncEnumerable = ref Unsafe.As<object, IAsyncEnumerable<object>> ( ref actionResult );
                        actionResult = asyncEnumerable.ToBlockingEnumerable ();
                    }
                }

                if (actionResult is IEnumerable enumerableAction && actionResult is not string) {

                    // Since enumeration can occur outside the router's context (e.g., while reading the HttpContent),
                    // errors might be thrown outside the router's context, preventing application-side error capture.
                    // The ToArray() below forces reading the enumerator into memory, ensuring any enumeration errors
                    // are thrown within the router's context.
                    ArrayList tempArray = new ArrayList ();
                    var enumerator = enumerableAction.GetEnumerator ();
                    while (enumerator.MoveNext ()) {
                        tempArray.Add ( enumerator.Current );
                    }

                    actionResult = tempArray.ToArray ();
                }

                result = ResolveAction ( actionResult );
            }
            catch (Exception ex) {
                if (parentServer!.ServerConfiguration.ThrowExceptions == false
                    && (ex is not HttpListenerException) /*the HttpServer__Core should handle HttpListenerException exceptions*/) {

                    if (CallbackErrorHandler is not null) {
                        handledException = ex;
                        result = CallbackErrorHandler ( ex, context );
                    }
                    else {
                        result = new HttpResponse ( HttpResponse.HTTPRESPONSE_UNHANDLED_EXCEPTION );
                        return new RouterExecutionResult ( result, matchedRoute, matchResult, ex );
                    }
                }
                else
                    throw;
            }
            finally {
                context.RouterResponse = result;
            }
            #endregion

            #region After-response global handlers
            if (InvokeRequestHandlerGroup ( RequestHandlerExecutionMode.AfterResponse, GlobalRequestHandlers, matchedRoute.BypassGlobalRequestHandlers, request, context, out rhResponse, out rhException )) {
                return new RouterExecutionResult ( rhResponse, matchedRoute, matchResult, rhException );
            }
            if (InvokeRequestHandlerGroup ( RequestHandlerExecutionMode.AfterResponse, matchedRoute.RequestHandlers, null, request, context, out rhResponse, out rhException )) {
                return new RouterExecutionResult ( rhResponse, matchedRoute, matchResult, rhException );
            }
            #endregion     
        }

        return new RouterExecutionResult ( context.RouterResponse, matchedRoute, matchResult, handledException );
    }
}
