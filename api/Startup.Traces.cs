using CommonLibrary.Extensions;
using CommonLibrary.Health;
using CommonLibrary.Types;
using CommonLibrary.Utils;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using RepoUniquePascalIdentifier.Configuration;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace RepoUniquePascalIdentifier
{
    public partial class Startup
    {
        /// <summary>
        /// The address of the node collector of the shard the app runs on, where the app sends its
        /// traces and its log lines over OTLP gRPC. The chart sets it from nodeCollectorEndpoint
        /// (infrastructure/Helm), and leaves it out while that value is empty, as it is in every
        /// environment today.
        /// </summary>
        public const string NodeCollectorEndpointSetting = "OTEL_EXPORTER_OTLP_ENDPOINT";

        /// <summary>
        /// The attribute that names the environment on every span and log line, beside the app's
        /// name.
        /// </summary>
        public const string DeploymentEnvironmentAttribute = "deployment.environment";

        // The attributes that hold the text of a database query: the name the recorder gives it
        // today, and the older name it gives it when a pod asks for the older names
        // (OTEL_SEMCONV_STABILITY_OPT_IN).
        private static readonly string[] DatabaseQueryTextAttributes = ["db.query.text", "db.statement"];

        // The attribute of a request span that holds the query text of the address it was called on.
        private const string RequestQueryTextAttribute = "url.query";

        // The attribute of an outgoing call span that holds the whole address it called, as the
        // recorder writes it: with any user name and password hidden, and the query's values.
        private const string CalledAddressAttribute = "url.full";

        // Where an address's query starts.
        private const char QueryStart = '?';

        // The node collector's address, read once at start-up. None when the shard names none.
        private Uri nodeCollector;

        /// <summary>
        /// Sends the app's traces to its shard's node collector when the shard names one: the span
        /// of each request the app takes and a span for each call it makes, over HttpClient and to
        /// its database, from which the dependency map draws the app's calls to other services.
        /// <code>
        ///   a request reaches the app, or the app calls another service or its database
        ///        |
        ///   OpenTelemetry records it as a span, named with the app's name and environment
        ///        |
        ///   the exporter sends the spans in batches, on a thread of its own, over gRPC
        ///        |
        ///   the shard's node collector for customer apps (on AWS,
        ///   http://customer-apps-collector.monitoring:4317, into the app's own store)
        /// </code>
        /// With no usable address, nothing of OpenTelemetry is added, so the app sends no OTLP and
        /// its records reach Application Insights as before (<see cref="SetupMonitoring"/>). The
        /// log lines go to the same address, through the logger (<see cref="NodeCollectorLogSink"/>).
        /// No figures are sent: the node collector takes none. Every trace is kept, as in every API
        /// template (decided 18 Dec 2026) and the platform's own services. As on the Application
        /// Insights path, the calls to the three health addresses are left out, and no span holds
        /// the query text of an address or the text of a database query (platform guide, section 7).
        /// A call the app makes while it answers a health address is sent, named by that address.
        /// </summary>
        private void SetupTraces(IServiceCollection services)
        {
            this.nodeCollector = ReadNodeCollectorEndpoint(Configuration);

            if (this.nodeCollector.IsEmpty())
            {
                WarnOfAnUnusableNodeCollectorAddress();

                return;
            }

            services.AddOpenTelemetry()
                .ConfigureResource(resource => NameTheApp(resource))
                .WithTracing(tracing => tracing
                    .SetSampler(new AlwaysOnSampler())
                    .AddAspNetCoreInstrumentation(request =>
                    {
                        request.Filter = context => !context.Request.Path.IsHealthTestAddress();
                        request.EnrichWithHttpRequest = (span, _) => span.SetTag(RequestQueryTextAttribute, null);
                    })
                    .AddHttpClientInstrumentation(call =>
                        call.EnrichWithHttpRequestMessage = (span, _) =>
                        {
                            NameTheRequestOf(span);

                            if (span.GetTagItem(CalledAddressAttribute) is string calledAddress
                                && calledAddress.Contains(QueryStart))
                            {
                                span.SetTag(CalledAddressAttribute, calledAddress[..calledAddress.IndexOf(QueryStart)]);
                            }
                        })
                    .AddSqlClientInstrumentation(databaseCall =>
                        databaseCall.EnrichWithSqlCommand = (span, _) =>
                        {
                            NameTheRequestOf(span);

                            foreach (var attribute in DatabaseQueryTextAttributes)
                            {
                                span.SetTag(attribute, null);
                            }
                        })
                    // Before the exporter, so a span is cut before the exporter holds it.
                    .AddProcessor(new LongValueCuttingSpanProcessor())
                    .AddOtlpExporter(exporter =>
                    {
                        PointAtTheNodeCollector(exporter, this.nodeCollector);
                        exporter.BatchExportProcessorOptions.MaxExportBatchSize = CollectorCallLimits.MostRecordsInOneCall;
                    }));
        }

        /// <summary>
        /// The node collector's address when it is set and is an http or https address, otherwise
        /// none. The logger, built before the app starts, reads it here too
        /// (<see cref="LoggingConfigurations"/>), so the traces and the log lines go to one address
        /// or both stay.
        /// </summary>
        public static Uri ReadNodeCollectorEndpoint(IConfiguration configuration)
        {
            return Uri.TryCreate(configuration[NodeCollectorEndpointSetting], UriKind.Absolute, out var address)
                && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
                ? address
                : null;
        }

        /// <summary>
        /// Points an exporter, of traces or of log lines, at the node collector, over gRPC.
        /// </summary>
        public static void PointAtTheNodeCollector(OtlpExporterOptions exporter, Uri nodeCollector)
        {
            exporter.Endpoint = nodeCollector;
            exporter.Protocol = OtlpExportProtocol.Grpc;
        }

        /// <summary>
        /// Gives what is sent to the node collector, spans and log lines alike, the app's name and
        /// its environment.
        /// </summary>
        public static ResourceBuilder NameTheApp(ResourceBuilder app)
        {
            return app
                .AddService(CloudRoleNameTelemetryInitializer.ServiceName)
                .AddAttributes(
                [
                    new KeyValuePair<string, object>(
                        DeploymentEnvironmentAttribute,
                        GeneralFunctions.RequestEnvironment.GetEnumStringValue()
                    ),
                ]);
        }

        // Writes the request's name on its span as soon as its route is known, so each log line and
        // outgoing call made from then on can take it from there (RequestOperationName). With no node
        // collector there is no such step.
        private void NameRequestsForTheNodeCollector(IApplicationBuilder app)
        {
            if (this.nodeCollector.IsEmpty())
            {
                return;
            }

            app.Use((context, next) =>
            {
                Activity.Current?.SetTag(RequestOperationName.Attribute, RequestOperationName.Build(context));

                return next(context);
            });
        }

        // The span of an outgoing call carries the name of the request it is made for. A call made
        // outside a request has none, and an attribute set to nothing is left out.
        private static void NameTheRequestOf(Activity outgoingCall)
        {
            outgoingCall.SetTag(RequestOperationName.Attribute, RequestOperationName.Find(outgoingCall));
        }

        // An address that is set and cannot be used is said in a warning line, since the app then
        // sends neither its traces nor its log lines.
        private void WarnOfAnUnusableNodeCollectorAddress()
        {
            var setting = Configuration[NodeCollectorEndpointSetting];

            if (setting.IsFull())
            {
                Log.Warning(
                    "The node collector's address in {Setting}, {NodeCollectorEndpoint}, is not an http or https address, so the app sends it no traces and no log lines.",
                    NodeCollectorEndpointSetting,
                    setting
                );
            }
        }
    }
}
