using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Extensions.Configuration;
using Serilog;
using System;

namespace RepoUniquePascalIdentifier.Configuration
{
    public class LoggingConfigurations
    {
        // Every Application Insights connection string names its instrumentation key. The setting of
        // an environment that was given no log store does not: it is empty or still a placeholder.
        private const string InstrumentationKeyPart = "InstrumentationKey=";

        /// <summary>
        /// Builds the logger from the settings of the environment this API runs in
        /// (<see cref="Startup.BuildConfiguration"/>). In Production, Staging and QualityAssurance
        /// its log messages and exceptions also go to that environment's log store, the one its
        /// requests go to. When the shard names a node collector, as on AWS, they go there too, as
        /// the app's traces do (<see cref="NodeCollectorLogSink"/>).
        /// </summary>
        public static ILogger GetLogger(IConfiguration configuration)
        {
            var loggerConfiguration = new LoggerConfiguration()
                .ReadFrom.Configuration(configuration);

            var hosted =
                CommonLibrary.Utils.GeneralFunctions.RequestEnvironment == CommonLibrary.Constants.Enums.Environments.Production ||
                CommonLibrary.Utils.GeneralFunctions.RequestEnvironment == CommonLibrary.Constants.Enums.Environments.Staging ||
                CommonLibrary.Utils.GeneralFunctions.RequestEnvironment == CommonLibrary.Constants.Enums.Environments.QualityAssurance;

            var connectionString = configuration.Get<AppSettings>().Monitoring?.AzureApplicationConnectionString;
            var hasLogStore = connectionString.IsFull() && connectionString.Contains(InstrumentationKeyPart, StringComparison.OrdinalIgnoreCase);

            if (hosted && hasLogStore)
            {
                loggerConfiguration.WriteTo.ApplicationInsights(BuildLogStoreTelemetryConfiguration(connectionString), TelemetryConverter.Traces);
            }

            var nodeCollector = Startup.ReadNodeCollectorEndpoint(configuration);

            if (nodeCollector.IsFull())
            {
                loggerConfiguration.WriteTo.Sink(new NodeCollectorLogSink(nodeCollector));
            }

            Log.Logger = loggerConfiguration.CreateLogger();

            if (hosted && !hasLogStore && nodeCollector.IsEmpty())
            {
                Log.Warning("This environment has no log store set (Monitoring:AzureApplicationConnectionString). Log messages stay on the console and in the log files.");
            }

            return Log.Logger;
        }

        /// <summary>
        /// The telemetry configuration the log messages and exceptions reach the log store
        /// through. It is the logger's own: the logger is built before the app starts, so before
        /// the configuration the app's other records go through (<see cref="Startup"/>), and the
        /// telemetry initializers each needs are added to each.
        /// </summary>
        public static TelemetryConfiguration BuildLogStoreTelemetryConfiguration(string connectionString)
        {
            var logStore = new TelemetryConfiguration { ConnectionString = connectionString };

            // Stamps each log message with the request it was written in, so a request can be read with its messages
            logStore.TelemetryInitializers.Add(new OperationCorrelationTelemetryInitializer());

            // Names the app as the cloud role of each log message and exception, as on the app's other records
            logStore.TelemetryInitializers.Add(new CloudRoleNameTelemetryInitializer());

            return logStore;
        }
    }
}