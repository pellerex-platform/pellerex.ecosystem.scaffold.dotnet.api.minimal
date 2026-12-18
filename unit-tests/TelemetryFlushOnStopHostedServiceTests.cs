using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;
using RepoUniquePascalIdentifier.Configuration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The records the app's telemetry still holds when the app stops are sent before it exits, as
    /// <see cref="TelemetryFlushOnStopHostedService"/> promises, so a pod's last requests reach the
    /// monitor. Each test starts the app with its telemetry on, as
    /// <see cref="QueryTextRemovingTelemetryInitializerTests"/> does, makes a call, stops the app as
    /// the host stops it when Kubernetes stops the pod, and reads what the channel that would send
    /// the records (<see cref="TelemetryChannelMock"/>) was asked to send. The tests never run while
    /// another app is recorded.
    /// </summary>
    [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
    public class TelemetryFlushOnStopHostedServiceTests
    {
        private const string SampleRoute = "v1/hello";

        // The name of ASP.NET Core's own hosted service that runs the web server.
        private const string WebServerHostedService = "GenericWebHostService";

        // A deployed app's host waits 30 seconds; a test needs no more than a moment to show the
        // wait ends with the stop time.
        private static readonly TimeSpan ShortStopTime = TimeSpan.FromSeconds(1);

        // Far longer than the short stop time, so a stop still running then is one that never ends.
        private static readonly TimeSpan LongestWaitForTheStop = TimeSpan.FromSeconds(20);

        [Test]
        public async Task LastRequestRecord_IsSent_WhenTheAppStops()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            await using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            var record = await ARequestRecordOfACallTo(app, channel);

            await app.DisposeAsync();

            await Assert.That(record).IsNotNull();
            await Assert.That(channel.RecordsHeldAtTheLastFlush.Contains(record)).IsTrue();
        }

        // The host stops its hosted services in the reverse order of their list, and the web server
        // finishes the calls under way when it stops. So with the flush ahead of the web server in
        // the list, the records of the last calls are made before they are sent. A call cannot be
        // left under way in a test: the in-memory server stops without waiting for it.
        [Test]
        public async Task LastRecords_AreSentAfterTheWebServerHasFinishedItsCalls_WhenTheAppStops()
        {
            using var factory = new WebApplicationFactory<Program>();

            var hostedServices = factory.Services.GetServices<IHostedService>().Select(service => service.GetType()).ToList();

            var flushPlace = hostedServices.IndexOf(typeof(TelemetryFlushOnStopHostedService));

            var webServerPlace = hostedServices.FindIndex(type => type.Name == WebServerHostedService);

            await Assert.That(flushPlace).IsGreaterThanOrEqualTo(0);
            await Assert.That(webServerPlace).IsGreaterThan(flushPlace);
        }

        // A monitor that takes the records and never answers keeps the flush going until the host's
        // stop time cuts it short. The stop then goes on and ends without a failure.
        [Test]
        public async Task App_StopsWithoutAFailure_WhenTheStopTimeCutsTheFlushShort()
        {
            var channel = new TelemetryChannelMock { MonitorNeverAnswers = true };

            using var factory = new WebApplicationFactory<Program>();

            var appWithAShortStopTime = factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.Configure<HostOptions>(options => options.ShutdownTimeout = ShortStopTime)
                )
            );

            var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(appWithAShortStopTime, channel);

            await ARequestRecordOfACallTo(app, channel);

            var stop = app.DisposeAsync().AsTask();

            var stopEnded = await Task.WhenAny(stop, Task.Delay(LongestWaitForTheStop)) == stop;

            await Assert.That(stopEnded).IsTrue();
            await Assert.That(stop.IsCompletedSuccessfully).IsTrue();
            await Assert.That(channel.TokenOfTheLastFlush.IsCancellationRequested).IsTrue();
        }

        // The request record of a call to the sample route, once the library has handed it to the
        // channel; the call carries a trace id of its own, so the record of no other call is read.
        private static async Task<RequestTelemetry> ARequestRecordOfACallTo(
            WebApplicationFactory<Program> app,
            TelemetryChannelMock channel
        )
        {
            using var client = app.CreateClient();

            var callTraceId = ActivityTraceId.CreateRandom();

            using var request = new HttpRequestMessage(HttpMethod.Get, SampleRoute);

            request.Headers.Add(HeaderNames.TraceParent, QueryTextRemovingTelemetryInitializerTests.ATraceParentFor(callTraceId));

            using var reply = await client.SendAsync(request);

            return await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == callTraceId.ToHexString()
            );
        }
    }
}