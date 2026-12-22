using CommonLibrary.Extensions;
using CommonLibrary.Health;
using CommonLibrary.Types;
using CommonLibrary.Utils;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using RepoUniquePascalIdentifier.Configuration;
using Serilog;
using System;
using System.Collections.Generic;

namespace RepoUniquePascalIdentifier
{
    public partial class Startup
    {
        /// <summary>
        /// The address of the node collector of the shard the app runs on, where the app sends its
        /// traces over OTLP gRPC. The chart sets it from nodeCollectorEndpoint (infrastructure/Helm),
        /// and leaves it out while that value is empty, as it is in every environment today.
        /// </summary>
        public const string NodeCollectorEndpointSetting = "OTEL_EXPORTER_OTLP_ENDPOINT";

        /// <summary>
        /// The attribute that names the environment on every span, beside the app's name.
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
        ///   the shard's node collector (on AWS, otel-collector.monitoring:4317, into X-Ray)
        /// </code>
        /// With no usable address, nothing of OpenTelemetry is added, so the app sends no OTLP and
        /// its records reach Application Insights as before (<see cref="SetupMonitoring"/>). Only
        /// traces are sent: the node collector refuses log lines from an app without a log group
        /// of its own, and takes no figures. Every trace is kept, as in every API template (decided
        /// 18 Dec 2026) and the platform's own services. As on the Application Insights path, the
        /// calls to the three health addresses are left out, and no span holds the query text of an
        /// address or the text of a database query (platform guide, section 7).
        /// </summary>
        private void SetupTraces(IServiceCollection services)
        {
            var nodeCollector = NodeCollectorEndpoint();

            if (nodeCollector.IsEmpty())
            {
                return;
            }

            services.AddOpenTelemetry()
                .ConfigureResource(resource => resource
                    .AddService(CloudRoleNameTelemetryInitializer.ServiceName)
                    .AddAttributes(
                    [
                        new KeyValuePair<string, object>(
                            DeploymentEnvironmentAttribute,
                            GeneralFunctions.RequestEnvironment.GetEnumStringValue()
                        ),
                    ]))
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
                            if (span.GetTagItem(CalledAddressAttribute) is string calledAddress
                                && calledAddress.Contains(QueryStart))
                            {
                                span.SetTag(CalledAddressAttribute, calledAddress[..calledAddress.IndexOf(QueryStart)]);
                            }
                        })
                    .AddSqlClientInstrumentation(databaseCall =>
                        databaseCall.EnrichWithSqlCommand = (span, _) =>
                        {
                            foreach (var attribute in DatabaseQueryTextAttributes)
                            {
                                span.SetTag(attribute, null);
                            }
                        })
                    .AddOtlpExporter(exporter =>
                    {
                        exporter.Endpoint = nodeCollector;
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                    }));
        }

        // The node collector's address when it is set and is an http or https address, otherwise
        // none. One set to anything else is said in a warning line, since the app then sends no
        // traces. It is read from the host's configuration, which holds the pod's environment
        // variables, as the app's secrets are (SetupConfiguration).
        private Uri NodeCollectorEndpoint()
        {
            var setting = Configuration[NodeCollectorEndpointSetting];

            if (setting.IsEmpty())
            {
                return null;
            }

            if (Uri.TryCreate(setting, UriKind.Absolute, out var address)
                && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps))
            {
                return address;
            }

            Log.Warning(
                "The node collector's address in {Setting}, {NodeCollectorEndpoint}, is not an http or https address, so the app sends no traces.",
                NodeCollectorEndpointSetting,
                setting
            );

            return null;
        }
    }
}
