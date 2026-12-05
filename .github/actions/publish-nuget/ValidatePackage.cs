using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;

if (args.Length < 3) {
    Console.Error.WriteLine ( "Usage: ValidatePackage <project> <nupkg> <smoke-test-or-empty> [dependency-nupkg ...]" );
    return 2;
}

string project = Path.GetFullPath ( args[0] );
string package = Path.GetFullPath ( args[1] );
string? smokeTest = args[2].Length == 0 ? null : Path.GetFullPath ( args[2] );
string temporaryRoot = Path.Combine ( Path.GetTempPath (), ".avi", "visualizations", DateTimeOffset.Now.ToString ( "yyyy-MM-dd-HH-mm-zz00" ), $"nuget-validation-{Guid.NewGuid ():N}" );
Directory.CreateDirectory ( temporaryRoot );
try {
    string feed = Directory.CreateDirectory ( Path.Combine ( temporaryRoot, "feed" ) ).FullName;
    var (packageId, packageVersion) = StagePackage ( package, feed );
    var mappedPackages = new List<XElement> { PackagePattern ( packageId ) };
    foreach (string dependency in args[3..]) {
        var (dependencyId, _) = StagePackage ( dependency, feed );
        mappedPackages.Add ( PackagePattern ( dependencyId ) );
    }

    using var projectProperties = JsonDocument.Parse ( RunDotnet ( Path.GetDirectoryName ( project )!, captureOutput: true,
        "msbuild", project, "-nologo", "-p:Configuration=Release", "-p:GeneratePackageOnBuild=false",
        "-getProperty:PackageId,PackageVersion,TargetFramework,TargetFrameworks" ) );
    var properties = projectProperties.RootElement.GetProperty ( "Properties" );
    if (!packageId.Equals ( ReadProperty ( properties, "PackageId" ), StringComparison.OrdinalIgnoreCase )
        || !packageVersion.Equals ( ReadProperty ( properties, "PackageVersion" ), StringComparison.OrdinalIgnoreCase )) {
        throw new InvalidDataException ( $"The package contains {packageId} {packageVersion}, but {project} expects {ReadProperty ( properties, "PackageId" )} {ReadProperty ( properties, "PackageVersion" )}." );
    }
    string frameworks = ReadProperty ( properties, "TargetFrameworks" );
    if (frameworks.Length == 0)
        frameworks = ReadProperty ( properties, "TargetFramework" );

    string nugetConfig = Path.Combine ( temporaryRoot, "NuGet.Config" );
    new XElement ( "configuration",
        new XElement ( "packageSources",
            new XElement ( "clear" ),
            new XElement ( "add", new XAttribute ( "key", "candidate" ), new XAttribute ( "value", feed ) ),
            new XElement ( "add", new XAttribute ( "key", "nuget.org" ), new XAttribute ( "value", "https://api.nuget.org/v3/index.json" ) ) ),
        new XElement ( "packageSourceMapping",
            new XElement ( "packageSource", new XAttribute ( "key", "candidate" ), mappedPackages ),
            new XElement ( "packageSource", new XAttribute ( "key", "nuget.org" ), PackagePattern ( "*" ) ) ) ).Save ( nugetConfig );

    string packages = Path.Combine ( temporaryRoot, "packages" );
    foreach (string framework in frameworks.Split ( ';', StringSplitOptions.TrimEntries )) {
        string consumer = Directory.CreateDirectory ( Path.Combine ( temporaryRoot, "consumer", framework ) ).FullName;
        new XElement ( "Project", new XAttribute ( "Sdk", "Microsoft.NET.Sdk" ),
            new XElement ( "PropertyGroup",
                new XElement ( "TargetFramework", framework ),
                new XElement ( "OutputType", "Exe" ) ),
            new XElement ( "ItemGroup",
                new XElement ( "PackageReference", new XAttribute ( "Include", packageId ), new XAttribute ( "Version", $"[{packageVersion}]" ) ) ) ).Save ( Path.Combine ( consumer, "Consumer.csproj" ) );
        RunDotnet ( consumer, captureOutput: false,
            "restore", "Consumer.csproj", "--configfile", nugetConfig, "--packages", packages, "--nologo", "-warnaserror:NU1603" );

        using var assemblyProperties = JsonDocument.Parse ( RunDotnet ( Path.GetDirectoryName ( project )!, captureOutput: true,
            "msbuild", project, "-nologo", "-p:Configuration=Release", "-p:GeneratePackageOnBuild=false", $"-p:TargetFramework={framework}",
            "-getProperty:AssemblyName,AssemblyVersion" ) );
        var assembly = assemblyProperties.RootElement.GetProperty ( "Properties" );
        ValidateAssemblies ( consumer, packages, packageId, framework, ReadProperty ( assembly, "AssemblyName" ), ReadProperty ( assembly, "AssemblyVersion" ) );

        if (smokeTest is not null) {
            File.Copy ( smokeTest, Path.Combine ( consumer, "Program.cs" ) );
            RunDotnet ( consumer, captureOutput: false, "run", "--project", "Consumer.csproj", "-c", "Release", "--no-restore" );
        }
    }
    return 0;
}
catch (Exception exception) {
    Console.Error.WriteLine ( exception.Message );
    return 1;
}
finally {
    Directory.Delete ( temporaryRoot, recursive: true );
}

static string ReadProperty ( JsonElement properties, string name ) => properties.GetProperty ( name ).GetString ()!;

static XElement PackagePattern ( string id ) => new ( "package", new XAttribute ( "pattern", id ) );

static (string Id, string Version) StagePackage ( string path, string feed ) {
    using var archive = ZipFile.OpenRead ( path );
    var manifest = archive.Entries.Single ( entry => entry.FullName.EndsWith ( ".nuspec", StringComparison.OrdinalIgnoreCase ) && !entry.FullName.Contains ( '/' ) );
    using var stream = manifest.Open ();
    var root = XDocument.Load ( stream ).Root!;
    var metadata = root.Element ( root.Name.Namespace + "metadata" )!;
    string id = metadata.Element ( root.Name.Namespace + "id" )!.Value;
    string version = metadata.Element ( root.Name.Namespace + "version" )!.Value;
    File.Copy ( path, Path.Combine ( feed, Path.GetFileName ( path ) ) );
    return (id, version);
}

static string RunDotnet ( string directory, bool captureOutput, params string[] arguments ) {
    var startInfo = new ProcessStartInfo ( "dotnet" ) {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = captureOutput
    };
    foreach (string argument in arguments)
        startInfo.ArgumentList.Add ( argument );

    using var process = Process.Start ( startInfo )!;
    string output = captureOutput ? process.StandardOutput.ReadToEnd () : "";
    process.WaitForExit ();
    if (process.ExitCode != 0)
        throw new InvalidOperationException ( $"dotnet {string.Join ( ' ', arguments )} exited with code {process.ExitCode}. {output}" );
    return output;
}

static void ValidateAssemblies ( string consumer, string packages, string packageId, string framework, string assemblyName, string assemblyVersion ) {
    using var document = JsonDocument.Parse ( File.ReadAllText ( Path.Combine ( consumer, "obj", "project.assets.json" ) ) );
    var libraries = document.RootElement.GetProperty ( "libraries" );
    var target = document.RootElement.GetProperty ( "targets" ).GetProperty ( framework );
    var assemblies = new Dictionary<string, (Version Version, string Package, string Path, string Asset)> ( StringComparer.OrdinalIgnoreCase );
    foreach (var dependency in target.EnumerateObject ()) {
        string id = dependency.Name.Split ( '/' )[0];
        if (!id.StartsWith ( "Sisk.", StringComparison.OrdinalIgnoreCase )
            || !dependency.Value.TryGetProperty ( "runtime", out var runtime )) {
            continue;
        }
        string packagePath = ReadProperty ( libraries.GetProperty ( dependency.Name ), "path" );
        foreach (var asset in runtime.EnumerateObject ()) {
            if (!asset.Name.EndsWith ( ".dll", StringComparison.OrdinalIgnoreCase ))
                continue;
            string path = Path.Combine ( packages, packagePath, asset.Name );
            var identity = AssemblyName.GetAssemblyName ( path );
            assemblies.Add ( identity.Name!, (identity.Version!, dependency.Name, path, asset.Name) );
        }
    }

    if (!assemblies.TryGetValue ( assemblyName, out var primary )
        || !primary.Package.StartsWith ( $"{packageId}/", StringComparison.OrdinalIgnoreCase )) {
        throw new InvalidDataException ( $"[{framework}] {packageId} does not provide the expected runtime assembly {assemblyName}." );
    }
    string expectedAsset = $"lib/{framework}/{assemblyName}.dll";
    if (!primary.Asset.Equals ( expectedAsset, StringComparison.OrdinalIgnoreCase ))
        throw new InvalidDataException ( $"[{framework}] {primary.Package} is missing {expectedAsset}; NuGet selected {primary.Asset} instead." );

    var version = Version.Parse ( assemblyVersion );
    var expected = new Version ( version.Major, version.Minor, Math.Max ( 0, version.Build ), Math.Max ( 0, version.Revision ) );
    if (primary.Version != expected)
        throw new InvalidDataException ( $"[{framework}] {primary.Package} ships {assemblyName} {primary.Version}, but the project expects {expected}." );

    foreach (var (name, source) in assemblies) {
        using var stream = File.OpenRead ( source.Path );
        using var reader = new PEReader ( stream );
        var metadata = reader.GetMetadataReader ();
        foreach (var handle in metadata.AssemblyReferences) {
            var reference = metadata.GetAssemblyReference ( handle );
            string dependency = metadata.GetString ( reference.Name );
            if (!dependency.StartsWith ( "Sisk.", StringComparison.OrdinalIgnoreCase ))
                continue;
            if (!assemblies.TryGetValue ( dependency, out var resolved ))
                throw new InvalidDataException ( $"[{framework}] {source.Package} ({name}) requires {dependency} {reference.Version}, but no Sisk package supplied it." );
            if (resolved.Version < reference.Version)
                throw new InvalidDataException ( $"[{framework}] {source.Package} ({name}) requires {dependency} {reference.Version}, but {resolved.Package} supplies {resolved.Version}." );
        }
    }
    Console.WriteLine ( $"[{framework}] Verified {primary.Package} ({assemblyName} {primary.Version}) and its Sisk assembly references." );
}
