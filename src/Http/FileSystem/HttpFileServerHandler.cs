// The Sisk Framework source code
// Copyright (c) 2024- PROJECT PRINCIPIUM and all Sisk contributors
//
// The code below is licensed under the MIT license as
// of the date of its publication, available at
//
// File name:   HttpFileServerHandler.cs
// Repository:  https://github.com/sisk-http/core

using System.Globalization;
using System.Text;
using System.Web;
using Sisk.Core.Helpers;
using Sisk.Core.Http.FileSystem.Converters;

namespace Sisk.Core.Http.FileSystem;

/// <summary>
/// Provides HTTP file-serving capabilities for a specified root directory, including optional directory listing and file conversion.
/// </summary>
public class HttpFileServerHandler {

    /// <summary>
    /// Gets or sets the absolute or relative path to the root directory from which files are served.
    /// </summary>
    public string RootDirectoryPath { get; set; }

    /// <summary>
    /// Gets or sets the optional route prefix that must be matched for requests to be handled by this instance.
    /// Matched prefix will be trimmed from the request path when resolving files.
    /// </summary>
    public string RoutePrefix { get; set; } = "/";

    /// <summary>
    /// Gets or sets a value indicating whether directory listing is enabled when an index file is not present.
    /// </summary>
    public bool AllowDirectoryListing { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether an <c>index.html</c> file is automatically served when a directory is requested.
    /// </summary>
    /// <value><see langword="true"/> to serve an index file if present; otherwise, <see langword="false"/>.</value>
    public bool AllowIndex { get; set; } = true;

    /// <summary>
    /// Gets the list of converters used to transform files before they are sent to the client.
    /// </summary>
    public List<HttpFileServerFileConverter> FileConverters { get; set; } = new ();

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpFileServerHandler"/> class with the specified root directory.
    /// </summary>
    /// <param name="rootDirectory">The root directory path to serve files from.</param>
    public HttpFileServerHandler ( string rootDirectory ) {
        RootDirectoryPath = rootDirectory;
        AllowDirectoryListing = false;
        FileConverters = [ new HttpFileAudioConverter (), new HttpFileVideoConverter () ];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpFileServerHandler"/> class using the current working directory as the root.
    /// </summary>
    public HttpFileServerHandler () : this ( Directory.GetCurrentDirectory () ) {
    }

    /// <summary>
    /// Determines whether the specified file-system entry is allowed to be listed.
    /// </summary>
    /// <param name="entryPath">The absolute or relative path of the entry to check.</param>
    /// <returns><see langword="true"/> if the entry is inside the configured root directory; otherwise, <see langword="false"/>.</returns>
    protected virtual bool IsEntryAllowedToListing ( string entryPath ) {

        if (!IsPathContainedInRoot ( entryPath )) {
            return false;
        }

        return !ContainsReparsePointBetweenRootAndPath ( entryPath );
    }

    /// <summary>
    /// Determines whether the specified path resolves under the configured root directory.
    /// </summary>
    protected virtual bool IsPathContainedInRoot ( string path ) {
        string normalizedPath = PathHelper.NormalizePath ( Path.GetFullPath ( path ) );
        string normalizedRootPath = PathHelper.NormalizePath ( Path.GetFullPath ( RootDirectoryPath ) );

        if (string.Equals ( normalizedPath, normalizedRootPath, StringComparison.OrdinalIgnoreCase )) {
            return true;
        }

        // 2026-12-26: Require a directory separator after the root so sibling directories sharing the
        // same prefix (for example, "public" and "public-secret") are not treated as contained.
        string normalizedRootPrefix = normalizedRootPath.EndsWith ( '/' )
            ? normalizedRootPath
            : normalizedRootPath + "/";

        return normalizedPath.StartsWith ( normalizedRootPrefix, StringComparison.InvariantCultureIgnoreCase );
    }

    /// <summary>
    /// Checks whether any segment between the configured root and the requested path is a symlink/reparse point.
    /// </summary>
    protected virtual bool ContainsReparsePointBetweenRootAndPath ( string path ) {
        string rootFullPath = Path.GetFullPath ( RootDirectoryPath );
        string candidatePath = Path.GetFullPath ( path );

        if (!IsPathContainedInRoot ( candidatePath )) {
            return true;
        }

        string currentPath = rootFullPath;

        if (HasReparsePoint ( currentPath )) {
            return true;
        }

        string relativePath = Path.GetRelativePath ( rootFullPath, candidatePath );

        // 2026-12-26: Defense in depth: reject paths that escape the root even if the containment
        // check above is overridden or bypassed (for example, a sibling directory with the same prefix).
        if (relativePath == ".." ||
            relativePath.StartsWith ( ".." + Path.DirectorySeparatorChar, StringComparison.Ordinal ) ||
            relativePath.StartsWith ( ".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal ) ||
            Path.IsPathRooted ( relativePath )) {
            return true;
        }

        if (relativePath == ".") {
            return false;
        }

        foreach (string segment in PathHelper.Split ( relativePath )) {
            currentPath = Path.Combine ( currentPath, segment );

            if (HasReparsePoint ( currentPath )) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether a file-system path is a symlink/reparse point.
    /// </summary>
    protected virtual bool HasReparsePoint ( string path ) {
        FileAttributes attributes;

        try {
            attributes = File.GetAttributes ( path );
        }
        catch {
            return false;
        }

        return (attributes & FileAttributes.ReparsePoint) != 0;
    }

    /// <summary>
    /// Determines whether the incoming HTTP request is allowed to proceed.
    /// </summary>
    /// <param name="request">The HTTP request to inspect.</param>
    /// <returns><see langword="true"/> to allow the request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// <see cref="HttpRequest.Path"/> may still contain percent-encoded characters for reserved
    /// characters (for example <c>%2F</c>, <c>%20</c>, or UTF-8 sequences). For path-based checks,
    /// override <see cref="IsRequestAllowed(HttpRequest, string)"/> instead, which receives the
    /// decoded path that is passed to <see cref="ResolvePath(string)"/>.
    /// </remarks>
    protected virtual bool IsRequestAllowed ( HttpRequest request ) {
        return true;
    }

    /// <summary>
    /// Determines whether the incoming HTTP request is allowed to proceed, based on the decoded request path.
    /// </summary>
    /// <param name="request">The HTTP request to inspect.</param>
    /// <param name="requestPath">
    /// The decoded request path (<c>Uri.UnescapeDataString(request.Path)</c>) that will be passed to <see cref="ResolvePath(string)"/>.
    /// </param>
    /// <returns><see langword="true"/> to allow the request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// Override this overload for path-based allow/deny checks: unlike <see cref="HttpRequest.Path"/>,
    /// <paramref name="requestPath"/> has percent-encoded characters decoded, so checks against it
    /// cannot be bypassed with encoded variants of the same path. The default implementation delegates
    /// to <see cref="IsRequestAllowed(HttpRequest)"/> for backward compatibility with existing subclasses.
    /// </remarks>
    protected virtual bool IsRequestAllowed ( HttpRequest request, string requestPath ) {
        return IsRequestAllowed ( request );
    }

    /// <summary>
    /// Resolves the specified virtual path to a physical file or directory within the root directory.
    /// </summary>
    /// <param name="path">The virtual path to resolve.</param>
    /// <returns>A <see cref="FileSystemInfo"/> instance for the resolved file or directory, or <see langword="null"/> if the path does not exist.</returns>
    protected virtual FileSystemInfo? ResolvePath ( string path ) {

        // trim route prefix
        string [] prefixParts = PathHelper.Split ( RoutePrefix );
        string [] pathParts = PathHelper.Split ( path );

        pathParts = pathParts.Skip ( prefixParts.Length ).ToArray ();
        path = PathHelper.CombinePaths ( pathParts );

        string fullPath = PathHelper.FilesystemCombinePaths ( allowRelativeReturn: false, Path.DirectorySeparatorChar, [ RootDirectoryPath, path ] );

        if (!IsPathContainedInRoot ( fullPath ) || ContainsReparsePointBetweenRootAndPath ( fullPath )) {
            return null;
        }

        if (Directory.Exists ( fullPath )) {
            return new DirectoryInfo ( fullPath );
        }
        else if (File.Exists ( fullPath )) {
            return new FileInfo ( fullPath );
        }
        else {
            return null;
        }
    }

    /// <summary>
    /// Generates an HTML directory listing for the specified directory and returns it as an HTTP response.
    /// </summary>
    /// <param name="directory">The directory whose contents will be listed.</param>
    /// <param name="request">The current HTTP request.</param>
    /// <returns>An <see cref="HttpResponse"/> containing the HTML directory listing.</returns>
    protected virtual HttpResponse ServeDirectoryListing ( DirectoryInfo directory, HttpRequest request ) {

        var directories = directory.GetDirectories ( "*.*", SearchOption.TopDirectoryOnly )
            .OrderBy ( f => f.Name )
            .Where ( f => IsEntryAllowedToListing ( f.FullName ) );

        var files = directory.GetFiles ( "*.*", SearchOption.TopDirectoryOnly )
            .OrderBy ( f => f.Name )
            .Where ( f => IsEntryAllowedToListing ( f.FullName ) );

        bool hasUpDirectory = directory.Parent != null && IsEntryAllowedToListing ( directory.Parent.FullName );

        StringBuilder listingBuilder = new ();

        if (hasUpDirectory) {
            listingBuilder.AppendLine ( CultureInfo.InvariantCulture, $"""
                <tr>
                    <td></td>
                    <td>
                        <a href="{PathHelper.NormalizePath ( PathHelper.Pop ( request.Path ), surroundWithDelimiters: true )}">
                            ..
                        </a>
                    </td>
                    <td></td>
                    <td></td>
                </tr>
                """ );
        }

        foreach (var dir in directories) {
            listingBuilder.AppendLine ( CultureInfo.InvariantCulture, $"""
                <tr>
                    <td>&lt;dir&gt;</td>
                    <td>
                        <a href="{PathHelper.CombinePaths ( request.Path, Uri.EscapeDataString ( dir.Name ) )}">
                            {HttpUtility.HtmlEncode ( dir.Name )}
                        </a>
                    </td>
                    <td></td>
                    <td>{dir.LastWriteTimeUtc.ToString ( "g", CultureInfo.InvariantCulture )}</td>
                </tr>
                """ );
        }
        foreach (var file in files) {
            listingBuilder.AppendLine ( CultureInfo.InvariantCulture, $"""
                <tr>
                    <td>&lt;file&gt;</td>
                    <td>
                        <a href="{PathHelper.CombinePaths ( request.Path, Uri.EscapeDataString ( file.Name ) )}">
                            {HttpUtility.HtmlEncode ( file.Name )}
                        </a>
                    </td>
                    <td>{SizeHelper.HumanReadableSize ( file.Length )}</td>
                    <td>{file.LastWriteTimeUtc.ToString ( "g", CultureInfo.InvariantCulture )}</td>
                </tr>
                """ );
        }

        string html = $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="UTF-8">
                <meta name="viewport" content="width=device-width, initial-scale=1.0">
                <title>Directory listing</title>
            </head>
            <body>
                <h1>Index of {request.Path}</h1>
                <table>
                    <thead>
                        <tr>
                            <th style="width: 50px">Type</th>
                            <th style="min-width: 200px">Name</th>
                            <th style="width: 100px">Size</th>
                            <th>Date modified (UTC)</th>
                        </tr>
                    </thead>
                    <tbody>
                        {listingBuilder}
                    </tbody>
                </table>
            </body>
            </html>
            """;

        return new HttpResponse ( 200 ) {
            Content = new HtmlContent ( html )
        };
    }

    /// <summary>
    /// Serves the specified file as an HTTP response, applying the first compatible converter if available.
    /// </summary>
    /// <param name="file">The file to serve.</param>
    /// <param name="request">The current HTTP request.</param>
    /// <returns>An <see cref="HttpResponse"/> containing the file or its converted representation.</returns>
    protected virtual HttpResponse ServeFile ( FileInfo file, HttpRequest request ) {
        foreach (HttpFileServerFileConverter converter in FileConverters) {
            if (converter.CanConvert ( file )) {
                return converter.Convert ( file, request );
            }
        }

        return new HttpResponse ( 200 ) {
            Content = new FileContent ( file )
        };
    }

    /// <summary>
    /// Processes the incoming HTTP request and returns the appropriate file or directory response.
    /// </summary>
    /// <param name="request">The HTTP request to handle.</param>
    /// <returns>An <see cref="HttpResponse"/> containing the requested resource, a directory listing, or an error status.</returns>
    public virtual HttpResponse HandleRequest ( HttpRequest request ) {

        string requestPath = Uri.UnescapeDataString ( request.Path );

        if (!IsRequestAllowed ( request, requestPath )) {
            return new HttpResponse ( System.Net.HttpStatusCode.Forbidden );
        }

        var resolvedEntry = ResolvePath ( requestPath );

        if (resolvedEntry is DirectoryInfo dirInfo) {

            if (AllowIndex && ResolvePath ( PathHelper.CombinePaths ( requestPath, "index.html" ) ) is FileInfo { Exists: true } indexHtmlFile) {

                return ServeFile ( indexHtmlFile, request );
            }
            else if (AllowIndex && ResolvePath ( PathHelper.CombinePaths ( requestPath, "index.htm" ) ) is FileInfo { Exists: true } indexHtmFile) {

                return ServeFile ( indexHtmFile, request );
            }
            else if (!AllowDirectoryListing) {

                return new HttpResponse ( System.Net.HttpStatusCode.Forbidden );
            }

            return ServeDirectoryListing ( dirInfo, request );
        }
        else if (resolvedEntry is FileInfo fileInfo) {
            return ServeFile ( fileInfo, request );
        }
        else {
            return new HttpResponse ( System.Net.HttpStatusCode.NotFound );
        }
    }
}
