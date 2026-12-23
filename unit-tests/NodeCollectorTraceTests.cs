using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RepoUniquePascalIdentifier.Configuration;
using Serilog;
using Serilog.Events;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The app sends its traces to the node collector of the shard it runs on when the shard names
    /// one in OTEL_EXPORTER_OTLP_ENDPOINT, as <see cref="Startup"/> promises (Startup.Traces), and
    /// sends no OTLP at all when it names none. The node collector is stood in for by
    /// <see cref="TraceCollectorMock"/>, which takes the spans over gRPC on a port of this computer.
    /// The recorders listen to every app in the process, so each test reads the spans of the trace
    /// its own call started, and these tests run one at a time with the tests that record the
    /// app's Application Insights records.
    /// </summary>
    [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
    public class NodeCollectorTraceTests
    {
        // The app's name, the repository's normalised name, filled in from the token when the app
        // is made, here as in the app's own code.
        private const string AppName = "RepoUniqueNormalisedIdentifier";

        // The environment the tests run the app in (TestSessionSetUp), as the app names it.
        private const string EnvironmentName = "development";

        private const string ServiceNameAttribute = "service.name";
        private const string CalledAddressAttribute = "url.full";
        private const string RequestPathAttribute = "url.path";
        private const string DatabaseSystemAttribute = "db.system.name";
        private const string GrpcContentType = "application/grpc";

        private const string SampleRoute = "v1/hello";
        private const string HealthAddress = "/health/live";
        private const string GatewayQuery = "?Key=Value";

        // What any part of the gateway's query would show: its key, whose value the recorders
        // would write as Redacted.
        private const string GatewayQueryKey = "Key=";
        private const string RequestQueryTextAttribute = "url.query";

        // The exporter's wait between two batches, in milliseconds: 100 in these tests, where it is
        // five seconds by default, so a span is sent soon after it ends.
        private const string WaitBetweenBatchesSetting = "OTEL_BSP_SCHEDULE_DELAY";
        private const string ShortWaitBetweenBatches = "100";

        // A collector address without its scheme, as a shard might name it by mistake.
        private const string AddressWithoutItsScheme = "otel-collector.monitoring:4317";

        // How many calls the app answers while the collector holds the exporter's call, and the
        // longest they may take together: far less than the ten seconds the exporter waits for the
        // collector's answer, which every call would add if it waited for the exporter. Each call
        // makes calls of its own, whose spans end while the app is still answering it.
        private const int CallsWhileTheCollectorIsSilent = 20;
        private static readonly TimeSpan LongestTimeForTheCalls = TimeSpan.FromSeconds(5);

        [Test]
        public async Task App_SendsNoTracesAtAll_WhenTheShardNamesNoNodeCollector()
        {
            using var factory = new WebApplicationFactory<Program>();

            using var client = factory.CreateClient();

            using var reply = await client.GetAsync(SampleRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(factory.Services.GetService<TracerProvider>()).IsNull();
            await Assert.That(factory.Services.GetService<MeterProvider>()).IsNull();
            await Assert.That(factory.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Count()).IsEqualTo(0);
        }

        // An address the exporter could not use is no address: the app warns that it sends no
        // traces and goes on as if the shard named none.
        [Test]
        [Arguments("")]
        [Arguments(AddressWithoutItsScheme)]
        public async Task App_SendsNoTracesAtAll_WhenTheShardsNodeCollectorAddressIsEmptyOrUnusable(string address)
        {
            var lines = new LogSinkMock();

            var appLog = Log.Logger;

            Log.Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(lines).CreateLogger();

            try
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = WithNodeCollector(factory, address);

                using var client = app.CreateClient();

                using var reply = await client.GetAsync(SampleRoute);

                var warnings = lines.LinesWritten
                    .Where(line => line.Level == LogEventLevel.Warning)
                    .Select(line => line.RenderMessage())
                    .Where(line => line.Contains(Startup.NodeCollectorEndpointSetting, StringComparison.Ordinal))
                    .ToArray();

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(app.Services.GetService<TracerProvider>()).IsNull();
                await Assert.That(warnings.Length).IsEqualTo(address.IsEmpty() ? 0 : 1);
            }
            finally
            {
                Log.Logger = appLog;
            }
        }

        [Test]
        public async Task RequestAndCallSpans_ReachTheNodeCollectorOverGrpcWithTheAppsNameAndEnvironment_WhenTheShardNamesOne()
        {
            await using var collector = await TraceCollectorMock.StartAsync();

            using var factory = new WebApplicationFactory<Program>();

            using var app = OutgoingCallsRouteMock.AddTo(WithNodeCollector(factory, collector.Address.ToString()));

            using var client = app.CreateClient();

            var traceId = ActivityTraceId.CreateRandom();

            using var reply = await client.SendAsync(ACallInTrace(traceId, OutgoingCallsRouteMock.Route));

            var requestSpan = await collector.WaitForSpanAsync(span => IsOfTrace(span, traceId) && span.Kind == ActivityKind.Server);

            var serviceCallSpan = await collector.WaitForSpanAsync(span =>
                IsOfTrace(span, traceId) && span.Kind == ActivityKind.Client && span.Attributes.ContainsKey(CalledAddressAttribute)
            );

            var databaseCallSpan = await collector.WaitForSpanAsync(span =>
                IsOfTrace(span, traceId) && span.Kind == ActivityKind.Client && span.Attributes.ContainsKey(DatabaseSystemAttribute)
            );

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(requestSpan).IsNotNull();
            await Assert.That(serviceCallSpan).IsNotNull();
            await Assert.That(databaseCallSpan).IsNotNull();

            foreach (var span in new[] { requestSpan, serviceCallSpan, databaseCallSpan })
            {
                await Assert.That(span.AppAttributes[ServiceNameAttribute]).IsEqualTo(AppName);
                await Assert.That(span.AppAttributes[Startup.DeploymentEnvironmentAttribute]).IsEqualTo(EnvironmentName);
            }

            await Assert.That(requestSpan.Attributes[RequestPathAttribute]).IsEqualTo("/v1/calls");
            await Assert.That(app.Services.GetService<MeterProvider>()).IsNull();
            await Assert.That(app.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Count()).IsEqualTo(0);
            await Assert.That(collector.ContentTypesReceived.Count).IsGreaterThan(0);
            await Assert.That(collector.ContentTypesReceived.All(type => type.StartsWith(GrpcContentType, StringComparison.Ordinal))).IsTrue();
        }

        // As on the Application Insights path: the platform's gateway adds a query to every call it
        // forwards, no log holds a query string, and a database query can hold the values it looks for.
        [Test]
        public async Task Spans_HoldNoQueryTextOfAnAddressOrOfADatabaseQuery_WhenTheAppIsCalledWithAQueryAndMakesCalls()
        {
            await using var collector = await TraceCollectorMock.StartAsync();

            using var factory = new WebApplicationFactory<Program>();

            using var app = OutgoingCallsRouteMock.AddTo(WithNodeCollector(factory, collector.Address.ToString()));

            using var client = app.CreateClient();

            var traceId = ActivityTraceId.CreateRandom();

            using var reply = await client.SendAsync(ACallInTrace(traceId, OutgoingCallsRouteMock.Route + GatewayQuery));

            var requestSpan = await collector.WaitForSpanAsync(span => IsOfTrace(span, traceId) && span.Kind == ActivityKind.Server);

            var serviceCallSpan = await collector.WaitForSpanAsync(span =>
                IsOfTrace(span, traceId) && span.Kind == ActivityKind.Client && span.Attributes.ContainsKey(CalledAddressAttribute)
            );

            var databaseCallSpan = await collector.WaitForSpanAsync(span =>
                IsOfTrace(span, traceId) && span.Kind == ActivityKind.Client && span.Attributes.ContainsKey(DatabaseSystemAttribute)
            );

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(requestSpan).IsNotNull();
            await Assert.That(serviceCallSpan).IsNotNull();
            await Assert.That(databaseCallSpan).IsNotNull();
            await Assert.That(requestSpan.Attributes.ContainsKey(RequestQueryTextAttribute)).IsFalse();
            await Assert.That(ValuesHolding(requestSpan, GatewayQueryKey)).IsEqualTo(string.Empty);
            await Assert.That(serviceCallSpan.Attributes[CalledAddressAttribute]).IsEqualTo(QueryTextRemovingTelemetryInitializerTests.CalledAddress);
            await Assert.That(ValuesHolding(serviceCallSpan, GatewayQueryKey)).IsEqualTo(string.Empty);
            await Assert.That(ValuesHolding(databaseCallSpan, "Orders WHERE")).IsEqualTo(string.Empty);
        }

        // As on the Application Insights path: Kubernetes calls the health addresses every minute,
        // and the health test writes its own line.
        [Test]
        public async Task CallToAHealthAddress_SendsNoSpan_WhenTheShardNamesANodeCollector()
        {
            await using var collector = await TraceCollectorMock.StartAsync();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithNodeCollector(factory, collector.Address.ToString());

            using var client = app.CreateClient();

            var healthTraceId = ActivityTraceId.CreateRandom();

            var sampleTraceId = ActivityTraceId.CreateRandom();

            using var healthReply = await client.SendAsync(ACallInTrace(healthTraceId, HealthAddress));

            using var sampleReply = await client.SendAsync(ACallInTrace(sampleTraceId, SampleRoute));

            // The sample call's span is sent in the same batch as the health call's would be, or a
            // later one, so once it has arrived the health call's span would have too.
            var sampleSpan = await collector.WaitForSpanAsync(span => IsOfTrace(span, sampleTraceId));

            var healthSpan = await collector.WaitForSpanAsync(span => IsOfTrace(span, healthTraceId) && span.Kind == ActivityKind.Server);

            await Assert.That(sampleSpan).IsNotNull();
            await Assert.That(healthSpan).IsNull();
        }

        [Test]
        public async Task Calls_AreAnsweredWithoutWaitingForTheExporter_WhenTheNodeCollectorNeverAnswers()
        {
            await using var collector = await TraceCollectorMock.StartAsync(neverAnswers: true);

            using var factory = new WebApplicationFactory<Program>();

            using var app = OutgoingCallsRouteMock.AddTo(WithNodeCollector(factory, collector.Address.ToString()));

            using var client = app.CreateClient();

            // A call that waited for the exporter would fail here, after five seconds, rather than
            // after the exporter's ten.
            client.Timeout = LongestTimeForTheCalls;

            var replies = new List<HttpStatusCode>();

            var timer = new Stopwatch();

            HttpStatusCode firstReplyStatus;

            bool exporterIsHeld;

            bool exporterIsStillHeld;

            try
            {
                using var firstReply = await client.GetAsync(OutgoingCallsRouteMock.Route);

                firstReplyStatus = firstReply.StatusCode;

                exporterIsHeld = await collector.WaitForAnExportHeldAsync();

                timer.Start();

                for (var call = 0; call < CallsWhileTheCollectorIsSilent; call++)
                {
                    using var reply = await client.GetAsync(OutgoingCallsRouteMock.Route);

                    replies.Add(reply.StatusCode);
                }

                timer.Stop();

                exporterIsStillHeld = collector.ExportsHeld > 0;
            }
            finally
            {
                // The collector lets go first, so the app's last batch, sent as it stops, is not
                // held too.
                await collector.DisposeAsync();
            }

            await Assert.That(firstReplyStatus).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(exporterIsHeld).IsTrue();
            await Assert.That(exporterIsStillHeld).IsTrue();
            await Assert.That(replies.Count(status => status == HttpStatusCode.OK)).IsEqualTo(CallsWhileTheCollectorIsSilent);
            await Assert.That(timer.Elapsed).IsLessThan(LongestTimeForTheCalls);
        }

        /// <summary>
        /// The app the given factory starts, with the shard naming the given node collector address,
        /// and the exporter sending a batch every tenth of a second.
        /// </summary>
        private static WebApplicationFactory<Program> WithNodeCollector(WebApplicationFactory<Program> factory, string address)
        {
            return factory.WithWebHostBuilder(builder =>
                builder
                    .UseSetting(Startup.NodeCollectorEndpointSetting, address)
                    .UseSetting(WaitBetweenBatchesSetting, ShortWaitBetweenBatches)
            );
        }

        // A call to the given address in the given trace, as a caller that sends the W3C trace
        // header makes it, so the test reads the spans of its own call and of no other.
        private static HttpRequestMessage ACallInTrace(ActivityTraceId traceId, string address)
        {
            var call = new HttpRequestMessage(HttpMethod.Get, address);

            call.Headers.Add(HeaderNames.TraceParent, QueryTextRemovingTelemetryInitializerTests.ATraceParentFor(traceId));

            return call;
        }

        private static bool IsOfTrace(ReceivedSpan span, ActivityTraceId traceId)
        {
            return span.TraceId == traceId.ToHexString();
        }

        // The span's name and attributes whose value holds the given text, one per line; empty when
        // none does.
        private static string ValuesHolding(ReceivedSpan span, string text)
        {
            return string.Join(
                "\n",
                span.Attributes
                    .Prepend(new KeyValuePair<string, string>(nameof(ReceivedSpan.Name), span.Name))
                    .Where(attribute => attribute.Value.Contains(text, StringComparison.Ordinal))
                    .Select(attribute => $"{attribute.Key}: {attribute.Value}")
            );
        }
    }
}
