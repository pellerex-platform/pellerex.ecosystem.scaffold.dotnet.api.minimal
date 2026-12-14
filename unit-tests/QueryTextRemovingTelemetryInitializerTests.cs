using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.AspNetCore.Extensions;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using RepoUniquePascalIdentifier.Configuration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The records the app sends to Application Insights hold no query text (the part of an address
    /// after the question mark), as <see cref="QueryTextRemovingTelemetryInitializer"/> promises: the
    /// platform's gateway adds a query to every call it forwards, and no log holds a query string.
    /// Each test starts the app with its telemetry on and reads the records the telemetry library
    /// hands to the channel that would send them. Only what is outside the process is stood in for:
    /// the channel (<see cref="TelemetryChannelMock"/>, which sends nothing), and the library parts
    /// that reach outside it (the live view and the cloud's machine details) are off. Sampling is off
    /// too, so no record a test waits for is left out. In one process the library records the
    /// requests and calls of one app only, the first whose telemetry starts, so these tests never
    /// run at the same time. The apps the other tests start never start their telemetry: their
    /// connection string is empty or a placeholder, and the library stops setting itself up there.
    /// </summary>
    [NotInParallel(OneAppRecordedAtATime)]
    public class QueryTextRemovingTelemetryInitializerTests
    {
        public const string OneAppRecordedAtATime = "OneAppRecordedAtATime";

        // A store on a reserved name that never resolves: the records stay in the stand-in channel.
        private const string ConnectionStringOfAStoreNobodyReaches =
            "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://telemetry.invalid/";

        // The query the platform's gateway adds to every call it forwards.
        private const string SampleRouteWithTheGatewayQuery = "v1/hello?Key=Value";
        private const string SampleRoute = "v1/hello";

        // Nothing listens on this port of the computer the tests run on, so the call fails at once
        // without leaving the computer, and the library records it all the same.
        private const string CalledAddress = "http://127.0.0.1:9/v1/orders";
        private const string CalledAddressWithQueryText = "http://127.0.0.1:9/v1/orders?Key=Value";

        // The library labels a call to Azure storage with its service instead of Http, keeping the
        // address it called.
        private const string AzureBlobCallType = "Azure blob";
        private const string HttpCallType = "Http";
        private const string BlobAddressWithQueryText = "https://receipts.blob.example.com/orders/42.pdf?sig=Value";

        private const string DatabaseCallType = "SQL";
        private const string DatabaseCommandText = "SELECT Name FROM Orders WHERE Id = ?";
        private const string LogMessage = "Is the order paid?";

        [Test]
        public async Task RequestRecord_KeepsItsPathAndLosesTheQueryText_WhenTheAppIsCalledWithAQuery()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithRecordsKeptIn(factory, channel);

            using var client = app.CreateClient();

            var callTraceId = ActivityTraceId.CreateRandom();

            using var request = new HttpRequestMessage(HttpMethod.Get, SampleRouteWithTheGatewayQuery);

            request.Headers.Add(HeaderNames.TraceParent, ATraceParentFor(callTraceId));

            using var reply = await client.SendAsync(request);

            var record = await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == callTraceId.ToHexString()
            );

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(record?.Url?.ToString()).IsEqualTo("http://localhost/v1/hello");
        }

        [Test]
        public async Task OutgoingCallRecord_KeepsItsAddressAndLosesTheQueryText_WhenTheAppCallsAnAddressWithAQuery()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithRecordsKeptIn(factory, channel);

            using var client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient();

            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(CalledAddressWithQueryText));

            var record = await channel.WaitForRecordAsync<DependencyTelemetry>(sent =>
                sent.Type == HttpCallType && sent.Data.StartsWith(CalledAddress, StringComparison.Ordinal)
            );

            await Assert.That(record?.Data).IsEqualTo("http://127.0.0.1:9/v1/orders");
        }

        [Test]
        public async Task OutgoingCallRecord_LosesTheQueryText_WhenTheLibraryLabelsTheCallWithItsAzureService()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithRecordsKeptIn(factory, channel);

            var call = new DependencyTelemetry { Type = AzureBlobCallType, Data = BlobAddressWithQueryText };

            app.Services.GetRequiredService<TelemetryClient>().TrackDependency(call);

            var record = await channel.WaitForRecordAsync<DependencyTelemetry>(sent => sent == call);

            await Assert.That(record?.Data).IsEqualTo("https://receipts.blob.example.com/orders/42.pdf");
        }

        [Test]
        public async Task Record_IsLeftAsItWas_WhenItsAddressHasNoQueryText()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithRecordsKeptIn(factory, channel);

            using var client = app.CreateClient();

            var callTraceId = ActivityTraceId.CreateRandom();

            using var request = new HttpRequestMessage(HttpMethod.Get, SampleRoute);

            request.Headers.Add(HeaderNames.TraceParent, ATraceParentFor(callTraceId));

            using var reply = await client.SendAsync(request);

            var call = new DependencyTelemetry { Type = HttpCallType, Data = CalledAddress };

            app.Services.GetRequiredService<TelemetryClient>().TrackDependency(call);

            var requestSent = await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == callTraceId.ToHexString()
            );

            var callSent = await channel.WaitForRecordAsync<DependencyTelemetry>(sent => sent == call);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(requestSent?.Url?.ToString()).IsEqualTo("http://localhost/v1/hello");
            await Assert.That(callSent?.Data).IsEqualTo("http://127.0.0.1:9/v1/orders");
        }

        // A database call record holds its command text, and a log line its message; either can
        // hold a question mark that starts no query.
        [Test]
        public async Task Record_IsLeftAlone_WhenItIsNotARequestOrAnOutgoingWebCall()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithRecordsKeptIn(factory, channel);

            var telemetryClient = app.Services.GetRequiredService<TelemetryClient>();

            var databaseCall = new DependencyTelemetry { Type = DatabaseCallType, Data = DatabaseCommandText };

            var logLine = new TraceTelemetry(LogMessage);

            telemetryClient.TrackDependency(databaseCall);

            telemetryClient.TrackTrace(logLine);

            var databaseCallSent = await channel.WaitForRecordAsync<DependencyTelemetry>(sent => sent == databaseCall);

            var logLineSent = await channel.WaitForRecordAsync<TraceTelemetry>(sent => sent == logLine);

            await Assert.That(databaseCallSent?.Data).IsEqualTo("SELECT Name FROM Orders WHERE Id = ?");
            await Assert.That(logLineSent?.Message).IsEqualTo("Is the order paid?");
        }

        /// <summary>
        /// The app the given factory starts, its telemetry on and its records kept in the given
        /// channel. The live view and the cloud's machine details would call addresses outside the
        /// process, and sampling could leave out the record a test waits for.
        /// </summary>
        public static WebApplicationFactory<Program> WithRecordsKeptIn(
            WebApplicationFactory<Program> factory,
            TelemetryChannelMock channel
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<ITelemetryChannel>(channel);

                    services.Configure<ApplicationInsightsServiceOptions>(options =>
                    {
                        options.ConnectionString = ConnectionStringOfAStoreNobodyReaches;
                        options.EnableQuickPulseMetricStream = false;
                        options.EnableAzureInstanceMetadataTelemetryModule = false;
                        options.EnableAdaptiveSampling = false;
                    });
                })
            );
        }

        /// <summary>
        /// The W3C trace header a caller sends: the request record carries its trace id, so the test
        /// reads the record of the call it made and of no other.
        /// </summary>
        public static string ATraceParentFor(ActivityTraceId traceId)
        {
            return $"00-{traceId.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01";
        }
    }
}
