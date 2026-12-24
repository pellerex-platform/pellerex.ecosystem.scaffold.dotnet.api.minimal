using CommonLibrary.Health;
using RepoUniquePascalIdentifier.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using System;
using System.IO;

namespace RepoUniquePascalIdentifier
{
    public class Program
    {
        /// <summary>
        /// The folder the vault's secrets are mounted in when the app runs in a container, one file
        /// per secret, named after the secret (infrastructure/Helm, volumeMounts). It is outside
        /// /root, which the app's own limited user cannot read.
        /// </summary>
        public const string SecretsFolder = "/mnt/secrets-store";

        public static void Main(string[] args)
        {
            Log.Logger = LoggingConfigurations.GetLogger(Startup.BuildConfiguration());

            try
            {
                Log.Information("Application starting up.");
                CreateHostBuilder(args).Build().Run();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "The application failed to start up correctly.");
            }
            finally
            {
                // Ensure to flush and stop internal timers/threads before application-exit (Avoid segmentation fault on Linux)
                Log.CloseAndFlush();
            }
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            //CreateDefaultBuilder calls AddUserSecrets when the EnvironmentName is Development. Secrets will be access through IConfiguration[Movies:ServiceApiKey]
            Host.CreateDefaultBuilder(args)
                .UseSerilog()
                // Registered before the web host, so it stops after it: the host stops its hosted
                // services in the reverse order, and the web server finishes the calls under way
                // when it stops, so the records of the last calls are made before they are sent.
                .ConfigureServices(services =>
                {
                    services.AddHostedService<TelemetryFlushOnStopHostedService>();
                })
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseStartup<Startup>();
                })
                // Started after the web host, so the health test starts once Startup.Configure has
                // finished: start-up work added there, such as a database update, is done before
                // the first test.
                .ConfigureServices(services =>
                {
                    services.StartHealthTest();
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
                })
                .ConfigureAppConfiguration((context, config) =>
                {
                    // The host has already read appsettings.json, then the environment's own file,
                    // then the environment variables. Container mode is read from those without
                    // adding any of them again, so each environment reads only its own file.
                    var settings = config.Build().Get<AppSettings>();

                    if (settings.ContainerMode)
                    {
                        if (Directory.Exists(SecretsFolder))
                        {
                            config.AddKeyPerFile(SecretsFolder);
                        }
                    }
                });
    }
}