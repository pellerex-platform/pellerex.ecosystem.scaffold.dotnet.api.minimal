using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Events;
using Serilog.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The health routes the platform calls to know the app has started, is alive and is ready.
    /// The app runs in memory from its own <see cref="Program"/> and <see cref="Startup"/>, so each
    /// route answers as it does when the app is deployed: one word, from the last result of the
    /// shared library's health test, which runs the checks tagged as tested when the app starts
    /// and then once a minute. The template has no check of its own. Where a test needs one, it
    /// adds the check a developer would add, with the tested tag, to the app it starts. A call to
    /// a health route leaves no request line in the log and no request record in Application
    /// Insights.
    /// </summary>
    public class HealthRouteTests
    {
        private const string StartupRoute = "health/startup";
        private const string LiveRoute = "health/live";
        private const string ReadyRoute = "health/ready";
        private const string SampleRoute = "v1/hello";
        private const string DevelopersCheck = "database";

        // The name the request log gives the path of the call a line is about.
        private const string RequestPathLogProperty = "RequestPath";

        // The name the log gives the class a line was written by.
        private const string SourceLogProperty = "SourceContext";

        // The shared library's health test and Microsoft's health check service both have this
        // word in the name of the class that writes their lines.
        private const string HealthSourceWord = "Health";

        // Where the template's settings set the level of the lines the log keeps, for every
        // source and for the sources named one by one.
        private const string LogLevelsSection = "Serilog:MinimumLevel";

        private static readonly string[] HealthRoutes =
        [
            StartupRoute,
            LiveRoute,
            ReadyRoute,
        ];

        // The health test first runs a moment after the app starts. The wait for it ends after
        // this long at most.
        private static readonly TimeSpan LongestWaitForTheFirstHealthTest = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PauseBetweenLooks = TimeSpan.FromMilliseconds(50);

        [Test]
        public async Task Each_health_route_answers_that_the_app_is_healthy()
        {
            using var app = new WebApplicationFactory<Program>();
            using var client = app.CreateClient();

            await WaitForTheFirstHealthTestAsync(client);

            foreach (var route in HealthRoutes)
            {
                using var reply = await client.GetAsync(route);
                var answer = await reply.Content.ReadAsStringAsync();

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(route);
                await Assert.That(answer).IsEqualTo("Healthy").Because(route);
                await Assert.That(reply.Content.Headers.ContentType?.MediaType).IsEqualTo("text/plain").Because(route);
            }
        }

        [Test]
        public async Task HealthTest_RunsTheCheckAndNoCallToAHealthRouteRunsIt_WhenACheckCarriesTheTestedTag()
        {
            var timesTheCheckRan = 0;

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDevelopersCheck(
                factory,
                () =>
                {
                    Interlocked.Increment(ref timesTheCheckRan);

                    return HealthCheckResult.Healthy();
                }
            );

            using var client = app.CreateClient();

            await WaitForTheFirstHealthTestAsync(client);

            foreach (var route in HealthRoutes)
            {
                using var reply = await client.GetAsync(route);
                var answer = await reply.Content.ReadAsStringAsync();

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(route);
                await Assert.That(answer).IsEqualTo("Healthy").Because(route);
            }

            await Assert.That(Volatile.Read(ref timesTheCheckRan)).IsEqualTo(1);
        }

        // The startup route still answers Healthy: it says the first health test has finished,
        // whatever it found, so Kubernetes moves on to the other two routes, takes the app out of
        // traffic on the ready route's answer and restarts it on the live route's.
        [Test]
        public async Task LiveAndReadyRoutes_AnswerUnhealthy_WhenACheckWithTheTestedTagFails()
        {
            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDevelopersCheck(
                factory,
                () => HealthCheckResult.Unhealthy()
            );

            using var client = app.CreateClient();

            await WaitForTheFirstHealthTestAsync(client);

            using var startupReply = await client.GetAsync(StartupRoute);
            using var liveReply = await client.GetAsync(LiveRoute);
            using var readyReply = await client.GetAsync(ReadyRoute);

            await Assert.That(startupReply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(await startupReply.Content.ReadAsStringAsync()).IsEqualTo("Healthy");
            await Assert.That(liveReply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(await liveReply.Content.ReadAsStringAsync()).IsEqualTo("Unhealthy");
            await Assert.That(readyReply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(await readyReply.Content.ReadAsStringAsync()).IsEqualTo("Unhealthy");
        }

        // For every call it answers Unhealthy, Microsoft's health check service would write an
        // Error line of its own. The template's settings keep those lines out, so a failing check
        // leaves the health test's line alone, once a minute, however often the routes are called.
        // The app is given a logger of the test's own, which keeps lines at the levels the
        // template's settings set, in a stand-in for where they go. Only the lines about health
        // are read, so a line the app's developer adds elsewhere does not fail the test.
        [Test]
        public async Task FailingCheck_LeavesTheHealthTestLineAlone_WhenTheLiveAndReadyRoutesAreCalled()
        {
            var lines = new LogSinkMock();

            var logLevels = new ConfigurationBuilder()
                .AddInMemoryCollection(Startup.BuildConfiguration().GetSection(LogLevelsSection).AsEnumerable())
                .Build();

            using var log = new LoggerConfiguration().ReadFrom.Configuration(logLevels).WriteTo.Sink(lines).CreateLogger();

            using var factory = new WebApplicationFactory<Program>();

            using var appWithAFailingCheck = WithTheDevelopersCheck(
                factory,
                () => HealthCheckResult.Unhealthy()
            );

            using var app = appWithAFailingCheck.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<ILoggerFactory>(new SerilogLoggerFactory(log))
                )
            );

            using var client = app.CreateClient();

            await WaitForTheFirstHealthTestAsync(client);

            using var liveReply = await client.GetAsync(LiveRoute);
            using var readyReply = await client.GetAsync(ReadyRoute);

            var healthLines = lines.LinesWritten
                .Where(line => SourceOf(line).Contains(HealthSourceWord, StringComparison.Ordinal))
                .Select(line => $"{line.Level} from {SourceOf(line)}")
                .ToArray();

            await Assert.That(liveReply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(readyReply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(string.Join(", ", healthLines)).IsEqualTo("Warning from CommonLibrary.Health.HealthTestHostedService");
        }

        // The request log is given a logger of the test's own, which keeps lines at Information
        // and above, the level the template's settings keep, in a stand-in for where they go.
        [Test]
        public async Task RequestLine_IsWrittenForTheSampleCallOnly_WhenTheHealthRoutesAndTheSampleRouteAreCalled()
        {
            var requestLines = new LogSinkMock();

            using var requestLog = new LoggerConfiguration().WriteTo.Sink(requestLines).CreateLogger();

            using var factory = new WebApplicationFactory<Program>();

            using var app = factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.Configure<RequestLoggingOptions>(options => options.Logger = requestLog)
                )
            );

            using var client = app.CreateClient();

            foreach (var route in HealthRoutes)
            {
                using var healthReply = await client.GetAsync(route);
            }

            using var sampleReply = await client.GetAsync(SampleRoute);

            // The sample call was made last, so once its line is there, a line of a health call
            // would be there too.
            var sampleLine = await requestLines.WaitForLineAsync(line => PathOf(line) == $"/{SampleRoute}");

            var pathsWithALine = requestLines.LinesWritten.Select(PathOf).ToArray();

            await Assert.That(sampleLine?.Level).IsEqualTo(LogEventLevel.Information);
            await Assert.That(string.Join(", ", pathsWithALine)).IsEqualTo("/v1/hello");
        }

        // The telemetry library records for one app at a time in a process, so this test never
        // runs while QueryTextRemovingTelemetryInitializerTests has its app recorded. The channel
        // also gets the request records of the apps other tests start meanwhile, so the calls of
        // this test carry one trace id of their own, and only the records of that trace are read.
        [Test]
        [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
        public async Task RequestRecord_IsKeptForTheSampleCallOnly_WhenTheHealthRoutesAndTheSampleRouteAreCalled()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            using var client = app.CreateClient();

            var traceIdOfTheCalls = ActivityTraceId.CreateRandom();

            foreach (var route in HealthRoutes.Append(SampleRoute))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, route);

                request.Headers.Add(
                    HeaderNames.TraceParent,
                    QueryTextRemovingTelemetryInitializerTests.ATraceParentFor(traceIdOfTheCalls)
                );

                using var reply = await client.SendAsync(request);
            }

            // The sample call was made last, so the record of a health call would arrive before
            // its record and be the first of the trace.
            var firstRecordOfTheCalls = await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == traceIdOfTheCalls.ToHexString()
            );

            await Assert.That(firstRecordOfTheCalls?.Url?.AbsolutePath).IsEqualTo("/v1/hello");
        }

        /// <summary>
        /// Waits until the health test has run for the first time, which the startup route says by
        /// answering Healthy, as Kubernetes waits before it asks the live and ready routes.
        /// </summary>
        public static async Task WaitForTheFirstHealthTestAsync(HttpClient client)
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForTheFirstHealthTest;

            while (DateTime.UtcNow < waitEndsAt)
            {
                using var reply = await client.GetAsync(StartupRoute);

                if (reply.IsSuccessStatusCode)
                {
                    return;
                }

                await Task.Delay(PauseBetweenLooks);
            }
        }

        // The app the given factory starts, with one check added the way a developer adds one in
        // Startup: on the app's health checks, under the tested tag.
        private static WebApplicationFactory<Program> WithTheDevelopersCheck(
            WebApplicationFactory<Program> factory,
            Func<HealthCheckResult> check
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services
                        .AddHealthChecks()
                        .AddCheck(DevelopersCheck, check, tags: [CommonLibrary.Constants.Health.TestedTag])
                )
            );
        }

        private static string PathOf(LogEvent requestLine)
        {
            return ((ScalarValue)requestLine.Properties[RequestPathLogProperty]).Value as string;
        }

        // The class a line was written by, empty for a line that names none.
        private static string SourceOf(LogEvent line)
        {
            return line.Properties.TryGetValue(SourceLogProperty, out var source)
                ? ((ScalarValue)source).Value as string
                : string.Empty;
        }
    }
}
