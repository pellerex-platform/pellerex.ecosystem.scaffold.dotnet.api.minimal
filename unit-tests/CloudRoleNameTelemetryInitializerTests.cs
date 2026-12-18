using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using RepoUniquePascalIdentifier.Configuration;
using Serilog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// Every record the app sends to Application Insights names the app as its cloud role, as
    /// <see cref="CloudRoleNameTelemetryInitializer"/> promises, so the monitor can tell which app
    /// sent it. The app sends its records through two telemetry configurations: the one its
    /// requests, outgoing calls, exceptions, measurements and events go through, and the logger's
    /// own, which its log lines and the exceptions the logger writes go through. Each test reads
    /// the records one of them hands to the channel that would send them
    /// (<see cref="TelemetryChannelMock"/>, which sends nothing). The tests that start the app
    /// start it as <see cref="QueryTextRemovingTelemetryInitializerTests"/> does, so they never run
    /// while its app is recorded.
    /// </summary>
    [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
    public class CloudRoleNameTelemetryInitializerTests
    {
        // The app's name, the repository's normalised name, filled in from the token when the app
        // is made, here as in the app's own code.
        private const string AppName = "RepoUniqueNormalisedIdentifier";

        private const string SampleRoute = "v1/hello";
        private const string HttpCallType = "Http";
        private const string LogMessage = "The order is paid.";
        private const string ErrorMessage = "The order could not be paid.";
        private const string EventName = "OrderPaid";
        private const string MeasurementName = "OrdersPaid";

        // A role the app's own code gives a record it sends for another part of its work.
        private const string RoleTheAppsCodeGives = "orders-reports";

        [Test]
        public async Task RequestRecord_NamesTheAppAsItsCloudRole_WhenTheAppIsCalled()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            using var client = app.CreateClient();

            var callTraceId = ActivityTraceId.CreateRandom();

            using var request = new HttpRequestMessage(HttpMethod.Get, SampleRoute);

            request.Headers.Add(HeaderNames.TraceParent, QueryTextRemovingTelemetryInitializerTests.ATraceParentFor(callTraceId));

            using var reply = await client.SendAsync(request);

            var record = await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == callTraceId.ToHexString()
            );

            await Assert.That(record?.Context.Cloud.RoleName).IsEqualTo(AppName);
        }

        [Test]
        public async Task OutgoingCallRecord_NamesTheAppAsItsCloudRole_WhenTheAppCallsAnotherService()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            using var client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient();

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.GetAsync(QueryTextRemovingTelemetryInitializerTests.CalledAddress)
            );

            var record = await channel.WaitForRecordAsync<DependencyTelemetry>(sent =>
                sent.Type == HttpCallType && sent.Data == QueryTextRemovingTelemetryInitializerTests.CalledAddress
            );

            await Assert.That(record?.Context.Cloud.RoleName).IsEqualTo(AppName);
        }

        // The measurement is one the library adds up and sends once a minute, or when it is
        // flushed, as the app's own measurements are.
        [Test]
        public async Task ExceptionEventMeasurementAndLogLineRecords_NameTheAppAsTheirCloudRole_WhenTheAppsCodeSendsThem()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            var telemetryClient = app.Services.GetRequiredService<TelemetryClient>();

            var exception = new ExceptionTelemetry(new InvalidOperationException(ErrorMessage));

            var appEvent = new EventTelemetry(EventName);

            var logLine = new TraceTelemetry(LogMessage);

            telemetryClient.TrackException(exception);

            telemetryClient.TrackEvent(appEvent);

            telemetryClient.TrackTrace(logLine);

            telemetryClient.GetMetric(MeasurementName).TrackValue(1);

            telemetryClient.Flush();

            var exceptionSent = await channel.WaitForRecordAsync<ExceptionTelemetry>(sent => sent == exception);

            var eventSent = await channel.WaitForRecordAsync<EventTelemetry>(sent => sent == appEvent);

            var logLineSent = await channel.WaitForRecordAsync<TraceTelemetry>(sent => sent == logLine);

            var measurementSent = await channel.WaitForRecordAsync<MetricTelemetry>(sent => sent.Name == MeasurementName);

            await Assert.That(exceptionSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
            await Assert.That(eventSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
            await Assert.That(logLineSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
            await Assert.That(measurementSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
        }

        // The logger is built with the log store's telemetry configuration the app's own logger is
        // built with, and its records are kept in the stand-in channel in place of being sent.
        [Test]
        public async Task LogLineAndExceptionRecords_NameTheAppAsTheirCloudRole_WhenTheLoggerSendsThemToTheLogStore()
        {
            var channel = new TelemetryChannelMock();

            using var logStore = LoggingConfigurations.BuildLogStoreTelemetryConfiguration(
                QueryTextRemovingTelemetryInitializerTests.ConnectionStringOfAStoreNobodyReaches
            );

            logStore.TelemetryChannel = channel;

            using var log = new LoggerConfiguration()
                .WriteTo.ApplicationInsights(logStore, TelemetryConverter.Traces)
                .CreateLogger();

            var error = new InvalidOperationException(ErrorMessage);

            log.Information(LogMessage);

            log.Error(error, ErrorMessage);

            var logLineSent = await channel.WaitForRecordAsync<TraceTelemetry>(sent => sent.Message == LogMessage);

            var exceptionSent = await channel.WaitForRecordAsync<ExceptionTelemetry>(sent => sent.Exception == error);

            await Assert.That(logLineSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
            await Assert.That(exceptionSent?.Context.Cloud.RoleName).IsEqualTo(AppName);
        }

        [Test]
        public async Task Record_KeepsItsCloudRole_WhenTheAppsCodeHasAlreadyNamedOne()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel);

            var appEvent = new EventTelemetry(EventName);

            appEvent.Context.Cloud.RoleName = RoleTheAppsCodeGives;

            app.Services.GetRequiredService<TelemetryClient>().TrackEvent(appEvent);

            var eventSent = await channel.WaitForRecordAsync<EventTelemetry>(sent => sent == appEvent);

            await Assert.That(eventSent?.Context.Cloud.RoleName).IsEqualTo("orders-reports");
        }
    }
}