// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   Router.SetRoute.cs
// Repository:  https://github.com/sisk-http/core

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Sisk.Core.Entity;
using Sisk.Core.Http;
using Sisk.Core.Http.FileSystem;
using Sisk.Core.Internal;

namespace Sisk.Core.Routing;

public partial class Router {
    static readonly BindingFlags SetObjectBindingFlag = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    #region AutoScan methods
    /// <summary>
    /// Scans for all types that implements the specified module type and associates an instance of each type to the router.
    /// </summary>
    /// <param name="moduleType">An class which implements <see cref="RouterModule"/>, or the router module itself.</param>
    /// <param name="searchAssembly">The assembly to search the module type in.</param>
    [RequiresUnreferencedCode ( SR.RequiresUnreferencedCode )]
    public void AutoScanModules ( Type moduleType, Assembly searchAssembly ) {
        if (moduleType == typeof ( RouterModule )) {
            throw new InvalidOperationException ( SR.Router_AutoScanModules_TModuleSameAssembly );
        }
        var types = searchAssembly.GetTypes ();
        for (int i = 0; i < types.Length; i++) {
            Type type = types [ i ];
            if (type.IsAssignableTo ( moduleType )) {
                /*
                    When scanning and finding an abstract class, the method checks whether
                    it directly implements RouterModule or whether there is no base-type first.

                    Abstract classes should not be included on the router.
                 */
                if (type == moduleType) {
                    ;
                }
                else if (type.IsAbstract) {
                    if (type.IsSealed) // static
                    {
                        SetObject ( type );
                    }
                }
                else {
                    object? instance = Activator.CreateInstance ( type );
                    if (instance is not null) {
                        SetObject ( instance );
                    }
                }
            }
        }
    }

    /// <summary>
    /// Scans for all types that implements <typeparamref name="TModule"/> and associates an instance of each type to the router. Note that, <typeparamref name="TModule"/> must be an <see cref="RouterModule"/> type and an accessible constructor
    /// for each type must be present.
    /// </summary>
    /// <typeparam name="TModule">An class which implements <see cref="RouterModule"/>, or the router module itself.</typeparam>
    /// <param name="assembly">The assembly to search <typeparamref name="TModule"/> in.</param>
    [RequiresUnreferencedCode ( SR.RequiresUnreferencedCode )]
    public void AutoScanModules<TModule> ( Assembly assembly ) where TModule : RouterModule
        => AutoScanModules ( typeof ( TModule ), assembly );

    /// <summary>
    /// Scans for all types that implements <typeparamref name="TModule"/> and associates an instance of each type to the router. Note
    /// that, <typeparamref name="TModule"/> must be an <see cref="RouterModule"/> type and an accessible constructor
    /// for each type must be present.
    /// </summary>
    /// <typeparam name="TModule">An class which implements <see cref="RouterModule"/>, or the router module itself.</typeparam>
    [RequiresUnreferencedCode ( SR.RequiresUnreferencedCode )]
    public void AutoScanModules<TModule> () where TModule : RouterModule
        => AutoScanModules<TModule> ( typeof ( TModule ).Assembly );
    #endregion

    #region Map* methods
    /// <summary>
    /// Maps a route into this router.
    /// </summary>
    /// <param name="route">The route to map.</param>
    public void Map ( Route route ) {
        if (IsReadOnly) {
            throw new InvalidOperationException ( SR.Router_ReadOnlyException );
        }

        if (Prefix is string prefix && (route.IsStatic || route.IsWildcard)) {
            route.Path = PathUtility.CombinePaths ( prefix, route.Path );
        }

        _routesList.Add ( route );
    }

    /// <summary>
    /// Maps route methods from an object instance.
    /// </summary>
    /// <param name="instance">The instance whose route methods will be mapped.</param>
    [RequiresUnreferencedCode ( SR.RequiresUnreferencedCode__RouterSetObject )]
    public void MapInstance ( object instance ) {
        Type attrClassType = instance.GetType ();
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, instance );
    }

    /// <summary>
    /// Maps route methods from a new instance of <typeparamref name="TInstance"/>.
    /// </summary>
    /// <typeparam name="TInstance">The type whose route methods will be mapped.</typeparam>
    public void MapInstance<[DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] TInstance> () where TInstance : notnull, new() {
        Type attrClassType = typeof ( TInstance );
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, new TInstance () );
    }

    /// <summary>
    /// Maps static route methods from <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The type whose static route methods will be mapped.</typeparam>
    public void MapType<[DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] T> () {
        Type attrClassType = typeof ( T );
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, null );
    }

    /// <summary>
    /// Maps static route methods from a type.
    /// </summary>
    /// <param name="type">The type whose static route methods will be mapped.</param>
    public void MapType ( [DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] Type type ) {
        MethodInfo [] methods = type.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, type, null );
    }

    /// <summary>
    /// Maps a collection of routes into this router.
    /// </summary>
    /// <param name="routes">The routes to map.</param>
    public void Map ( IEnumerable<Route> routes ) {
        foreach (var r in routes)
            Map ( r );
    }

    /// <summary>
    /// Maps a route using the specified method, path and action.
    /// </summary>
    /// <param name="method">The route method to match.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route action.</param>
    public void Map ( RouteMethod method, string path, Delegate? action ) {
        Map ( new Route ( method, path, action ) );
    }

    /// <summary>
    /// Maps a route using the specified method, path, action and request handlers.
    /// </summary>
    /// <param name="method">The route method to match.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route action.</param>
    /// <param name="requestHandlers">Handlers that run before or after the route action.</param>
    public void Map ( RouteMethod method, string path, Delegate? action, IRequestHandler []? requestHandlers = null ) {
        Map ( new Route ( method, path, null, action, requestHandlers ) );
    }

    /// <summary>
    /// Maps a file system route.
    /// </summary>
    /// <param name="routePath">The route path that exposes the file system handler.</param>
    /// <param name="rootDirectory">The root directory to serve.</param>
    public void MapFileSystem ( string routePath, string rootDirectory ) {
        Map ( HttpFileServer.CreateServingRoute ( routePath, rootDirectory ) );
    }

    /// <summary>
    /// Maps a file system route using a custom handler.
    /// </summary>
    /// <param name="routePath">The route path that exposes the file system handler.</param>
    /// <param name="fileServerHandler">The file system handler.</param>
    /// <param name="requestHandlers">Handlers that run before or after the route action.</param>
    public void MapFileSystem ( string routePath, HttpFileServerHandler fileServerHandler, IRequestHandler []? requestHandlers = null ) {
        Map ( HttpFileServer.CreateServingRoute ( routePath, fileServerHandler, requestHandlers ) );
    }

    /// <summary>
    /// Maps an GET route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapGet ( string path, Delegate action )
        => Map ( RouteMethod.Get, path, action );

    /// <summary>
    /// Maps an GET route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapGet ( string path, RouteAction action )
        => Map ( RouteMethod.Get, path, action );

    /// <summary>
    /// Maps an POST route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPost ( string path, Delegate action )
        => Map ( RouteMethod.Post, path, action );

    /// <summary>
    /// Maps an POST route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPost ( string path, RouteAction action )
        => Map ( RouteMethod.Post, path, action );

    /// <summary>
    /// Maps an PUT route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPut ( string path, Delegate action )
        => Map ( RouteMethod.Put, path, action );

    /// <summary>
    /// Maps an PUT route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPut ( string path, RouteAction action )
        => Map ( RouteMethod.Put, path, action );

    /// <summary>
    /// Maps an DELETE route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapDelete ( string path, Delegate action )
        => Map ( RouteMethod.Delete, path, action );

    /// <summary>
    /// Maps an DELETE route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapDelete ( string path, RouteAction action )
        => Map ( RouteMethod.Delete, path, action );

    /// <summary>
    /// Maps an PATCH route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPatch ( string path, Delegate action )
        => Map ( RouteMethod.Patch, path, action );

    /// <summary>
    /// Maps an PATCH route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapPatch ( string path, RouteAction action )
        => Map ( RouteMethod.Patch, path, action );

    /// <summary>
    /// Maps an QUERY route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapQuery ( string path, Delegate action )
        => Map ( RouteMethod.Query, path, action );

    /// <summary>
    /// Maps an QUERY route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapQuery ( string path, RouteAction action )
        => Map ( RouteMethod.Query, path, action );

    /// <summary>
    /// Maps an route which matches any HTTP method, using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapAny ( string path, Delegate action )
        => Map ( RouteMethod.Any, path, action );

    /// <summary>
    /// Maps an route which matches any HTTP method, using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapAny ( string path, RouteAction action )
        => Map ( RouteMethod.Any, path, action );

    /// <summary>
    /// Maps an OPTIONS route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapOptions ( string path, Delegate action )
        => Map ( RouteMethod.Options, path, action );

    /// <summary>
    /// Maps an OPTIONS route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapOptions ( string path, RouteAction action )
        => Map ( RouteMethod.Options, path, action );

    /// <summary>
    /// Maps an HEAD route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapHead ( string path, Delegate action )
        => Map ( RouteMethod.Head, path, action );

    /// <summary>
    /// Maps an HEAD route using the specified path and action function.
    /// </summary>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void MapHead ( string path, RouteAction action )
        => Map ( RouteMethod.Head, path, action );
    #endregion

    #region Deprecated SetRoute methods

    /// <summary>
    /// Defines the specified collection of routes.
    /// </summary>
    /// <param name="routes">The routes to be defined.</param>
#if NET9_0_OR_GREATER
    public void SetRoutes ( params IEnumerable<Route> routes ) {
#else
    public void SetRoutes ( params Route [] routes ) {
#endif
        foreach (var route in routes)
            SetRoute ( route );
    }

    /// <summary>
    /// Defines an route with their method, path and action function.
    /// </summary>
    /// <param name="method">The route method to be matched. "Any" means any method that matches their path.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void SetRoute ( RouteMethod method, string path, RouteAction action )
        => SetRoute ( new Route ( method, path, action ) );

    /// <summary>
    /// Defines an route with their method, path and action function.
    /// </summary>
    /// <param name="method">The route method to be matched. "Any" means any method that matches their path.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    public void SetRoute ( RouteMethod method, string path, Delegate action )
        => SetRoute ( new Route ( method, path, action ) );

    /// <summary>
    /// Defines an route with their method, path, action function and name.
    /// </summary>
    /// <param name="method">The route method to be matched. "Any" means any method that matches their path.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    /// <param name="name">The route name.</param>
    public void SetRoute ( RouteMethod method, string path, Delegate action, string? name )
        => SetRoute ( new Route ( method, path, name, action, null ) );

    /// <summary>
    /// Defines an route with their method, path, action function, name and request handlers.
    /// </summary>
    /// <param name="method">The route method to be matched. "Any" means any method that matches their path.</param>
    /// <param name="path">The route path.</param>
    /// <param name="action">The route function to be called after matched.</param>
    /// <param name="name">The route name.</param>
    /// <param name="middlewares">Handlers that run before calling your route action.</param>
    public void SetRoute ( RouteMethod method, string path, Delegate action, string? name, IRequestHandler [] middlewares )
        => SetRoute ( new Route ( method, path, name, action, middlewares ) );

    /// <summary>
    /// Defines an route in this Router instance.
    /// </summary>
    /// <param name="r">The route to be defined in the Router.</param>
    public void SetRoute ( Route r ) {
        Map ( r );
    }
    #endregion

    #region Deprecated SetObject methods

    /// <summary>
    /// Searches for all instance and static methods that are marked with an attribute of
    /// type <see cref="RouteAttribute"/> in the specified object and creates routes
    /// for these methods.
    /// </summary>
    /// <param name="attrClassInstance">The instance of the class where the methods are. The routing methods must be marked with any <see cref="RouteAttribute"/>.</param>
    /// <exception cref="Exception">An exception is thrown when a method has an erroneous signature.</exception>
    [RequiresUnreferencedCode ( SR.RequiresUnreferencedCode__RouterSetObject )]
    public void SetObject ( object attrClassInstance ) {
        Type attrClassType = attrClassInstance.GetType ();
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, attrClassInstance );
    }

    /// <summary>
    /// Searches for all instance and static methods that are marked with an attribute of
    /// type <see cref="RouteAttribute"/> in the specified object and creates routes
    /// for these methods.
    /// </summary>
    /// <param name="attrClassType">The type of the class where the methods are. The routing methods must be marked with any <see cref="RouteAttribute"/>.</param>
    public void SetObject ( [DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] Type attrClassType ) {
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, null );
    }

    /// <summary>
    /// Searches for all instance and static methods that are marked with an attribute of
    /// type <see cref="RouteAttribute"/> in the specified object and creates routes
    /// for these methods.
    /// </summary>
    /// <param name="attrClassType">The type of the class where the methods are. The routing methods must be marked with any <see cref="RouteAttribute"/>.</param>
    /// <param name="instance">The instance of the object where the route methods are.</param>
    public void SetObject ( [DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] Type attrClassType, object instance ) {
        MethodInfo [] methods = attrClassType.GetMethods ( SetObjectBindingFlag );
        SetObjectInternal ( methods, attrClassType, instance );
    }

    /// <summary>
    /// Searches for all instance and static methods that are marked with an attribute of
    /// type <see cref="RouteAttribute"/> in the specified object and creates routes
    /// for these methods.
    /// </summary>
    /// <typeparam name="TObject">The type of the class where the methods are. The routing methods must be marked with any <see cref="RouteAttribute"/>.</typeparam>
    /// <exception cref="Exception">An exception is thrown when a method has an erroneous signature.</exception>
    public void SetObject<[DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] TObject> () {
        SetObject ( typeof ( TObject ) );
    }

    /// <summary>
    /// Searches for all instance and static methods that are marked with an attribute of
    /// type <see cref="RouteAttribute"/> in the specified object and creates routes
    /// for these methods.
    /// </summary>
    /// <param name="instance">The instance of <typeparamref name="TObject"/> to invoke the instance methods on.</param>
    /// <typeparam name="TObject">The type of the class where the methods are. The routing methods must be marked with any <see cref="RouteAttribute"/>.</typeparam>
    /// <exception cref="Exception">An exception is thrown when a method has an erroneous signature.</exception>
    public void SetObject<[DynamicallyAccessedMembers ( DynamicallyAccessedMemberTypes.All )] TObject> ( TObject instance ) where TObject : notnull {
        SetObject ( typeof ( TObject ), instance );
    }

    private void SetObjectInternal ( MethodInfo [] methods, Type callerType, object? instance ) {
        RouterModule? rmodule = instance as RouterModule;

        // RouterModule.Prefix (including empty) overrides RoutePrefixAttribute; the attribute
        // is only used when the module prefix is null (or there is no router module).
        object [] callerTypeLevelHandlers = callerType.GetCustomAttributes ( true );
        List<IRequestHandler> callerAttrReqHandlers = new List<IRequestHandler> ( callerTypeLevelHandlers.Length );
        Dictionary<string, object?> callerMetadata = new Dictionary<string, object?> ( StringComparer.OrdinalIgnoreCase );
        string? prefix = rmodule?.Prefix;

        // search for an RoutePrefix handler
        for (int i = 0; i < callerTypeLevelHandlers.Length; i++) {
            object attr = callerTypeLevelHandlers [ i ];

            if (attr is RoutePrefixAttribute rprefix) {
                if (prefix is null) {
                    prefix = rprefix.Prefix;
                }
            }
            else if (attr is RequestHandlerAttribute rhattr) {
                callerAttrReqHandlers.Add ( rhattr.Activate () );
            }
        }

        // RouteMetadata must be applied from the most-base to the most-derived type:
        // GetCustomAttributes(true) returns derived attributes first, so applying them
        // in reflection order would let base values overwrite derived ones (2026-12-26).
        ApplyRouteMetadataFromHierarchy ( callerType, callerMetadata );

        for (int imethod = 0; imethod < methods.Length; imethod++) {
            MethodInfo method = methods [ imethod ];

            if (instance is null && !method.Attributes.HasFlag ( MethodAttributes.Static )) {
                continue;
            }

            List<RouteAttribute> routeAttributes = new List<RouteAttribute> ();
            object [] methodAttributes = method.GetCustomAttributes ( true );

            List<IRequestHandler> methodAttrReqHandlers = new List<IRequestHandler> ( methodAttributes.Length );
            Dictionary<string, object?> routeMetadata = new Dictionary<string, object?> ( callerMetadata, StringComparer.OrdinalIgnoreCase );

            methodAttrReqHandlers.AddRange ( callerAttrReqHandlers );
            if (rmodule is not null)
                methodAttrReqHandlers.AddRange ( rmodule.RequestHandlers );

            for (int imethodAttribute = 0; imethodAttribute < methodAttributes.Length; imethodAttribute++) {
                object attrInstance = methodAttributes [ imethodAttribute ];

                if (attrInstance is RequestHandlerAttribute reqHandlerAttr) {
                    methodAttrReqHandlers.Add ( reqHandlerAttr.Activate () );
                }
                else if (attrInstance is RouteAttribute routeAttributeItem) {
                    routeAttributes.Add ( routeAttributeItem );
                }
            }

            // RouteMetadata must be applied from the base method to the most-derived
            // override for the same reason as the class-level metadata above. Applying
            // it after the class metadata copy preserves method-over-class precedence.
            ApplyRouteMetadataFromHierarchy ( method, routeMetadata );

            foreach (var routeAttribute in routeAttributes) {
                try {
                    string path = routeAttribute.Path;

                    if (prefix is not null && !routeAttribute.UseRegex) {
                        path = PathUtility.CombinePaths ( prefix, path );
                    }

                    Route route = routeAttribute.UseRegex switch {
                        true => new RegexRoute (),
                        false => new Route ()
                    };

                    route.Method = routeAttribute.Method;
                    route.Path = path;
                    route.Name = routeAttribute.Name;
                    route.RequestHandlers = methodAttrReqHandlers.ToArray ();
                    route.LogMode = routeAttribute.LogMode;
                    route.UseCors = routeAttribute.UseCors;

                    foreach (var (key, value) in routeMetadata) {
                        route.Bag [ key ] = value;
                    }

                    if (!route.TrySetRouteAction ( method, instance, out Exception? ex )) {
                        throw ex;
                    }

                    if (rmodule is not null) {
                        rmodule.CallRouteCreating ( route );

                        if (rmodule._wasSetupCalled == false)
                            rmodule.CallOnSetup ( this );
                    }

                    Map ( route );
                }
                catch (Exception ex) {
                    throw new InvalidOperationException ( SR.Format ( SR.Router_Set_Exception, method.DeclaringType?.FullName, method.Name ), ex );
                }
            }
        }
    }

    // Applies RouteMetadata declared on each level of the type hierarchy, from the
    // most-base to the most-derived type, so the most specific value wins for a key
    // while distinct keys from every level coexist (2026-12-26, SISK-ROUTING-METADATA-001).
    private static void ApplyRouteMetadataFromHierarchy ( Type type, Dictionary<string, object?> metadata ) {
        List<Type> hierarchy = new List<Type> ();

        for (Type? current = type; current is not null && current != typeof ( object ); current = current.BaseType) {
            hierarchy.Add ( current );
        }

        for (int i = hierarchy.Count - 1; i >= 0; i--) {
            foreach (RouteMetadataAttribute attribute in hierarchy [ i ].GetCustomAttributes ( typeof ( RouteMetadataAttribute ), inherit: false )) {
                metadata [ attribute.Key ] = attribute.Value;
            }
        }
    }

    // Applies RouteMetadata declared on each level of the method override chain, from
    // the base definition to the most-derived override, so an override value wins over
    // the base method value for the same key (2026-12-26, SISK-ROUTING-METADATA-001).
    // GetBaseDefinition() jumps straight to the root virtual definition and skips
    // intermediate overrides, so each hierarchy level between the declaring type and
    // the root definition is inspected for its own declaration of the same slot.
    private static void ApplyRouteMetadataFromHierarchy ( MethodInfo method, Dictionary<string, object?> metadata ) {
        if (method.DeclaringType is null) {
            object [] attributes = method.GetCustomAttributes ( true );

            for (int i = attributes.Length - 1; i >= 0; i--) {
                if (attributes [ i ] is RouteMetadataAttribute attribute) {
                    metadata [ attribute.Key ] = attribute.Value;
                }
            }

            return;
        }

        MethodInfo rootDefinition = method.GetBaseDefinition ();

        List<Type> hierarchy = new List<Type> ();

        for (Type? current = method.DeclaringType; current is not null; current = current.BaseType) {
            hierarchy.Add ( current );

            if (current == rootDefinition.DeclaringType) {
                break;
            }
        }

        hierarchy.Reverse ();

        foreach (Type level in hierarchy) {
            MethodInfo? levelMethod = FindDeclaredRouteMethod ( level, rootDefinition );

            if (levelMethod is null) {
                continue;
            }

            foreach (RouteMetadataAttribute attribute in levelMethod.GetCustomAttributes ( typeof ( RouteMetadataAttribute ), inherit: false )) {
                metadata [ attribute.Key ] = attribute.Value;
            }
        }
    }

    // Finds the method declared on the given hierarchy level that belongs to the same
    // virtual slot as the root definition, or null when the level does not declare it.
    // SetObject entry points already require unreferenced code, so reflecting over the
    // hierarchy levels of an already-discovered route method adds no new trimmer risk.
    [SuppressMessage ( "Trimming", "IL2070", Justification = "Route methods are discovered by reflection in SetObject, which already requires unreferenced code." )]
    private static MethodInfo? FindDeclaredRouteMethod ( Type level, MethodInfo rootDefinition ) {
        MethodInfo [] declaredMethods = level.GetMethods ( SetObjectBindingFlag | BindingFlags.DeclaredOnly );

        for (int i = 0; i < declaredMethods.Length; i++) {
            MethodInfo candidate = declaredMethods [ i ];
            MethodInfo candidateRoot = candidate.GetBaseDefinition ();

            bool isSameRouteMethod =
                candidateRoot.MetadataToken == rootDefinition.MetadataToken &&
                candidateRoot.DeclaringType == rootDefinition.DeclaringType;

            if (isSameRouteMethod) {
                return candidate;
            }
        }

        return null;
    }
    #endregion

    private HttpResponse RewriteHandler ( string rewriteInto, HttpRequest request ) {
        string newPath = rewriteInto;
        foreach (StringValue item in request.RouteParameters) {
            // Rewrite targets are paths, so encode with path semantics: space becomes
            // %20 (not '+') and a literal '+' becomes %2B.
            newPath = newPath.Replace ( $"<{item.Name}>", Uri.EscapeDataString ( item.Value ?? string.Empty ), MatchRoutesIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal );
        }

        return new HttpResponse () {
            Status = HttpStatusInformation.Found,
            Headers = new HttpHeaderCollection () {
                Location = newPath
            }
        };
    }

    private Route? GetCollisionRoute ( RouteMethod method, string path ) {
        ArgumentNullException.ThrowIfNull ( path );
        HttpStringInternals.AssertRoute ( path );

        for (int i = 0; i < _routesList.Count; i++) {
            Route r = _routesList [ i ];
            bool methodMatch =
                method == RouteMethod.Any || r.Method == RouteMethod.Any ||
                ( method & r.Method ) != 0;
            bool pathMatch = r.IsWildcard
                ? r.Match ( path, this ).Success
                : HttpStringInternals.IsRoutePatternMatch ( r.Path, path, MatchRoutesIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal );

            if (pathMatch & methodMatch) {
                return r;
            }
        }
        return null;
    }

    /// <exclude/>
    public static Router operator + ( Router r, Route route ) {
        r.Map ( route );
        return r;
    }
}
