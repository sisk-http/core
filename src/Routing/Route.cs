// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   Route.cs
// Repository:  https://github.com/sisk-http/core

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Sisk.Core.Entity;
using Sisk.Core.Internal;

namespace Sisk.Core.Routing {

    /// <summary>
    /// Represents an HTTP route to be matched by an <see cref="Router"/>.
    /// </summary>
    public class Route {
        internal RouteAction? _singleParamCallback;
        internal ParameterlessRouteAction? _parameterlessRouteAction;

        internal bool _isAsyncEnumerable;
        internal bool _isAsyncTask;
        private string path;

        /// <summary>
        /// Matches the mapped prefix and its descendants, or any path without a prefix.
        /// Static routes take precedence over this fallback.
        /// </summary>
        public const string AnyPath = "/<<ANY>>";

        /// <summary>
        /// Gets or sets an <see cref="TypedValueDictionary"/> for this route, which can hold contextual variables
        /// for this <see cref="Route"/> object.
        /// </summary>
        public TypedValueDictionary Bag { get; set; } = new TypedValueDictionary ( StringComparer.OrdinalIgnoreCase );

        /// <summary>
        /// Gets an boolean indicating if this <see cref="Route"/> action return is an asynchronous <see cref="Task"/>.
        /// </summary>
        public bool IsAsync { get => _isAsyncTask; }

        /// <summary>
        /// Gets or sets how this route can write messages to log files on the server.
        /// </summary>
        public LogOutput LogMode { get; set; } = LogOutput.Both;

        /// <summary>
        /// Gets if this route is interpreted as an regular expression. This property is kept for compatibility
        /// and is only <see langword="true"/> for <see cref="RegexRoute"/> instances.
        /// </summary>
        [Obsolete ( "Use RegexRoute to create regex routes, or check if the route is an RegexRoute." )]
        public bool UseRegex => this is RegexRoute;

        /// <summary>
        /// Gets or sets whether this route should send Cross-Origin Resource Sharing headers in the response.
        /// </summary>
        public bool UseCors { get; set; } = true;

        /// <summary>
        /// Gets or sets the matching HTTP method.
        /// </summary>
        public RouteMethod Method { get; set; }

        /// <summary>
        /// Gets or sets the path expression that will be interpreted by the router and validated by the requests.
        /// </summary>
        public string Path {
            get {
                return path;
            }
            set {
                string oldPath = path;
                path = value;
                OnPathModified ( oldPath, value );
            }
        }

        /// <summary>
        /// Gets or sets the route name.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// Gets whether the router can redirect requests to this route into their trailing-slash path when
        /// <see cref="Http.HttpServerConfiguration.ForceTrailingSlash"/> is enabled.
        /// </summary>
        public virtual bool AllowRewrites => true;

        /// <summary>
        /// Gets whether this route strictly matches its <see cref="Path"/> as an route template.
        /// </summary>
        /// <remarks>
        /// Static routes are matched before non-static routes, are validated for route collisions and receive
        /// the router <see cref="Router.Prefix"/>. Non-static routes, such as <see cref="RegexRoute"/> and
        /// <see cref="PrefixRoute"/>, interpret their path dynamically: they are matched after every static route,
        /// in their registration order, and are not validated for route collisions. Routes which override
        /// <see cref="Match"/> with a different semantic than route templates should also override this property.
        /// </remarks>
        public virtual bool IsStatic => !IsWildcard;

        internal bool IsWildcard => this is not (RegexRoute or PrefixRoute) && Path.EndsWith ( AnyPath, StringComparison.Ordinal );

        /// <summary>
        /// Gets or sets the function that is called after the route is matched with the request.
        /// </summary>
        public Delegate? Action {
            get {
                if (_parameterlessRouteAction != null) {
                    return _parameterlessRouteAction;
                }
                else {
                    return _singleParamCallback;
                }
            }
            set {
                if (value is null) {
                    _parameterlessRouteAction = null;
                    _singleParamCallback = null;
                    _isAsyncTask = false;
                    _isAsyncEnumerable = false;
                }
                else if (!TrySetRouteAction ( value.Method, value.Target, out Exception? ex )) {
                    throw ex;
                }
            }
        }

        internal bool TrySetRouteAction ( MethodInfo method, object? target, [NotNullWhen ( false )] out Exception? ex ) {
            if (Delegate.CreateDelegate ( typeof ( RouteAction ), target, method, false ) is RouteAction raction) {
                _singleParamCallback = raction;
                _parameterlessRouteAction = null;
            }
            else if (Delegate.CreateDelegate ( typeof ( ParameterlessRouteAction ), target, method, false ) is ParameterlessRouteAction parameterlessRouteAction) {
                _singleParamCallback = null;
                _parameterlessRouteAction = parameterlessRouteAction;
            }
            else {
                ex = new ArgumentException ( SR.Router_Set_InvalidType );
                return false;
            }

            Exception? CheckAsyncReturnParameters ( Type asyncOutType ) {
                if (asyncOutType.GenericTypeArguments.Length == 0) {
                    return new InvalidOperationException ( SR.Format ( SR.Route_Action_AsyncMissingGenericType, this ) );
                }
                else {
                    Type genericAssignType = asyncOutType.GenericTypeArguments [ 0 ];
                    if (genericAssignType.IsValueType) {
                        return new NotSupportedException ( SR.Route_Action_ValueTypeSet );
                    }
                }
                return null;
            }

            _isAsyncTask = false;
            _isAsyncEnumerable = false;

            var retType = method.ReturnType;
            if (retType.IsValueType) {
                ex = new NotSupportedException ( SR.Route_Action_ValueTypeSet );
                return false;
            }
            else if (retType.IsAssignableTo ( typeof ( RouteTask ) )) {
                _isAsyncTask = true;
            }
            else if (retType.IsAssignableTo ( typeof ( Task ) )) {
                _isAsyncTask = true;
                if (CheckAsyncReturnParameters ( retType ) is Exception rex) {
                    ex = rex;
                    return false;
                }
            }
            else if (retType.IsGenericType && retType.GetGenericTypeDefinition () == typeof ( IAsyncEnumerable<> )) {
                _isAsyncEnumerable = true;
                if (CheckAsyncReturnParameters ( retType ) is Exception rex) {
                    ex = rex;
                    return false;
                }
            }

            ex = null;
            return true;
        }

        /// <summary>
        /// Gets or sets the request handlers instances to run before the route action.
        /// </summary>
        public IRequestHandler [] RequestHandlers { get; set; } = Array.Empty<IRequestHandler> ();

        /// <summary>
        /// Gets or sets the global request handlers instances that will not run on this route.
        /// </summary>
        public IRequestHandler [] BypassGlobalRequestHandlers { get; set; } = Array.Empty<IRequestHandler> ();

        /// <summary>
        /// Tests if the specified request path matches this route path. The HTTP method is validated
        /// by the <see cref="Router"/> after the path matches.
        /// </summary>
        /// <remarks>
        /// When overriding this method with a semantic other than route templates, also override
        /// <see cref="IsStatic"/> to return <see langword="false"/>.
        /// </remarks>
        /// <param name="requestPath">The request path to test.</param>
        /// <param name="router">The router which is matching this route.</param>
        /// <returns>A <see cref="RouteMatch"/> with the match result and the captured route parameters.</returns>
        public virtual RouteMatch Match ( string requestPath, Router router ) {
            return HttpStringInternals.IsReqPathMatch ( Path, requestPath,
                router.MatchRoutesIgnoreCase ?
                    StringComparison.OrdinalIgnoreCase :
                    StringComparison.Ordinal );
        }

        /// <summary>
        /// Called after the <see cref="Path"/> property is changed.
        /// </summary>
        /// <param name="oldPath">The previous route path.</param>
        /// <param name="newPath">The new route path.</param>
        protected virtual void OnPathModified ( string oldPath, string newPath ) {
        }

        /// <summary>
        /// Creates an new <see cref="Route"/> instance with given parameters.
        /// </summary>
        /// <param name="method">The matching HTTP method. If it is "Any", the route will just use the path expression to be matched, not the HTTP method.</param>
        /// <param name="path">The path expression that will be interpreted by the router and validated by the requests.</param>
        /// <param name="action">The function that is called after the route is matched with the request.</param>
        public Route ( RouteMethod method, string path, Delegate? action ) {
            Method = method;
            this.path = path;
            Action = action;
        }

        /// <summary>
        /// Creates an new <see cref="Route"/> instance with given parameters.
        /// </summary>
        /// <param name="method">The matching HTTP method. If it is "Any", the route will just use the path expression to be matched, not the HTTP method.</param>
        /// <param name="path">The path expression that will be interpreted by the router and validated by the requests.</param>
        /// <param name="name">The route name. It allows it to be found by other routes and makes it easier to create links.</param>
        /// <param name="action">The function that is called after the route is matched with the request.</param>
        /// <param name="handlers">The RequestHandlers to run before the route's Action.</param>
        public Route ( RouteMethod method, string path, string? name, Delegate? action, IRequestHandler []? handlers ) {
            Method = method;
            this.path = path;
            Name = name;
            Action = action;
            RequestHandlers = handlers ?? Array.Empty<IRequestHandler> ();
        }

        /// <summary>
        /// Creates an new <see cref="Route"/> instance with no parameters.
        /// </summary>
        public Route () {
            path = "/";
        }

        /// <summary>
        /// Gets an string notation for this <see cref="Route"/> object.
        /// </summary>
        public override string ToString () {
            return $"[{Method.ToString ().ToUpperInvariant ()} {path}] {Name ?? Action?.Method.Name ?? "<no action>"}";
        }
        #region Helper constructors

        /// <summary>
        /// Creates a route that responds to HTTP GET requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for GET requests.</returns>
        public static Route Get ( string path, Delegate? action ) => new Route ( RouteMethod.Get, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP GET requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for GET requests.</returns>
        public static Route Get ( string path, RouteAction action ) => new Route ( RouteMethod.Get, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP POST requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for POST requests.</returns>
        public static Route Post ( string path, Delegate? action ) => new Route ( RouteMethod.Post, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP POST requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for POST requests.</returns>
        public static Route Post ( string path, RouteAction action ) => new Route ( RouteMethod.Post, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP PUT requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for PUT requests.</returns>
        public static Route Put ( string path, Delegate? action ) => new Route ( RouteMethod.Put, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP PUT requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for PUT requests.</returns>
        public static Route Put ( string path, RouteAction action ) => new Route ( RouteMethod.Put, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP PATCH requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for PATCH requests.</returns>
        public static Route Patch ( string path, Delegate? action ) => new Route ( RouteMethod.Patch, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP PATCH requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for PATCH requests.</returns>
        public static Route Patch ( string path, RouteAction action ) => new Route ( RouteMethod.Patch, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP HEAD requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for HEAD requests.</returns>
        public static Route Head ( string path, Delegate? action ) => new Route ( RouteMethod.Head, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP HEAD requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for HEAD requests.</returns>
        public static Route Head ( string path, RouteAction action ) => new Route ( RouteMethod.Head, path, action );

        /// <summary>
        /// Creates a route that responds to any HTTP request method.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for any request method.</returns>
        public static Route Any ( string path, Delegate? action ) => new Route ( RouteMethod.Any, path, action );

        /// <summary>
        /// Creates a route that responds to any HTTP request method.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for any request method.</returns>
        public static Route Any ( string path, RouteAction action ) => new Route ( RouteMethod.Any, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP DELETE requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for DELETE requests.</returns>
        public static Route Delete ( string path, Delegate? action ) => new Route ( RouteMethod.Delete, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP DELETE requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for DELETE requests.</returns>
        public static Route Delete ( string path, RouteAction action ) => new Route ( RouteMethod.Delete, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP OPTIONS requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for OPTIONS requests.</returns>
        public static Route Options ( string path, Delegate? action ) => new Route ( RouteMethod.Options, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP OPTIONS requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for OPTIONS requests.</returns>
        public static Route Options ( string path, RouteAction action ) => new Route ( RouteMethod.Options, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP QUERY requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for QUERY requests.</returns>
        public static Route Query ( string path, Delegate? action ) => new Route ( RouteMethod.Query, path, action );

        /// <summary>
        /// Creates a route that responds to HTTP QUERY requests.
        /// </summary>
        /// <param name="path">The URL path for the route.</param>
        /// <param name="action">The action to be executed when the route is matched.</param>
        /// <returns>A <see cref="Route"/> object configured for QUERY requests.</returns>
        public static Route Query ( string path, RouteAction action ) => new Route ( RouteMethod.Query, path, action );
        #endregion
    }

    /// <summary>
    /// Determines the way the server can write log messages. This enumerator is for giving permissions for certain contexts
    /// to be able or not to write to the server logs, such as <see cref="Http.HttpServerConfiguration.AccessLogsStream"/> and <see cref="Http.HttpServerConfiguration.ErrorsLogsStream"/>.
    /// </summary>
    [Flags]
    public enum LogOutput {
        /// <summary>
        /// Determines that the context or the route can write log messages only to the access logs through <see cref="Http.HttpServerConfiguration.AccessLogsStream"/>.
        /// </summary>
        AccessLog = 1 << 1,

        /// <summary>
        /// Determines that the context or the route can write error messages only to the error logs through <see cref="Http.HttpServerConfiguration.ErrorsLogsStream"/>.
        /// </summary>
        ErrorLog = 1 << 2,

        /// <summary>
        /// Determines that the context or the route can write log messages to both error and access logs.
        /// </summary>
        Both = AccessLog | ErrorLog,

        /// <summary>
        /// Determines that the context or the route cannot write any log messages.
        /// </summary>
        None = 0
    }
}