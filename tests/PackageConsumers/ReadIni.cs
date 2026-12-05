using System;
using System.IO;
using Sisk.Core.Http;
using Sisk.Core.Http.Hosting;
using Sisk.IniConfiguration;

const string iniPath = "smoke.ini";
const int expectedContentLength = 12345;
File.WriteAllText ( iniPath, $"[Server]\nMaximumContentLength={expectedContentLength}\n" );

HttpServerHostContextBuilder.CatchConfigurationExceptions = HttpServerHostContextBuilderExceptionMode.Throw;
var host = HttpServer.CreateBuilder ()
    .UsePortableConfiguration ( configuration => configuration
        .WithConfigFile ( iniPath )
        .WithConfigReader<IniConfigurationReader> () )
    .Build ();

long actualContentLength = host.ServerConfiguration.MaximumContentLength;
if (actualContentLength != expectedContentLength)
    throw new InvalidOperationException ( $"Expected MaximumContentLength={expectedContentLength}, got {actualContentLength}." );

Console.WriteLine ( $"Read the INI and applied MaximumContentLength={actualContentLength}." );
