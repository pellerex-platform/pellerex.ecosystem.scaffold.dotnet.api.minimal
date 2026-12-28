using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RepoUniquePascalIdentifier.Configuration;
using Serilog;
using Serilog.Events;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The app sends its log lines to the node collector of the shard it runs on when the shard
    /// names one in OTEL_EXPORTER_OTLP_ENDPOINT, as <see cref="NodeCollectorLogSink"/> promises, and
    /// sends none when it names none. The app's own logger writes the lines, built by
    /// <see cref="LoggingConfigurations"/> from the app's own settings with the address added, and
    /// the node collector is stood in for by <see cref="NodeCollectorMock"/>. The logger is one for
    /// the whole process, so each test reads the lines of its own call or with its own text, and
    /// these tests run one at a time with the others that change it.
    /// </summary>
    [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
    public class NodeCollectorLineTests
    {
        // The app's name, the repository's normalised name, filled in from the token when the app
        // is made, here as in the app's own code.
        private const string AppName = "RepoUniqueNormalisedIdentifier";

        // The environment the tests run the app in (TestSessionSetUp), as the app names it.
        private const string EnvironmentName = "development";

        private const string ServiceNameAttribute = "service.name";
        private const string CorrelationIdHeader = "X-Correlation-Id";
        private const string ACorrelationId = "order-42-call";
        private const string GatewayQuery = "?Key=Value";
        private const string HealthAddress = "/health/live";
        private const string LineOfATest = "The line this test looks for.";
        private const string LineBeforeTheRoute = "The line written before the route is known.";
        private const string LateLine = "The line written after the request is over.";
        private const string NoLogStoreWarning = "This environment has no log store set";
        private const string NameOfTheRequest = "GET /v1/orders/{id}";
        private const string AddressWithABrokenCharacter = "/v1/%ff";
        private const string LineBeforeTheBrokenOne = "The line before the broken one.";
        private const string LineAfterTheBrokenOne = "The line after the broken one.";

        // Half of a character that is written as a pair, in the middle of a text, and the text as
        // it arrives: with the replacement character in place of the half.
        private const string BrokenText = "caf\ud800 order";
        private const string BrokenTextAsItArrives = "caf\ufffd order";

        // OpenTelemetry's numbers for the levels of a line.
        private const int InformationLevel = 9;
        private const int ErrorLevel = 17;

        // As many errors as the library would send in one call by itself.
        private const int ErrorsInABurst = 512;

        // The lines and the traces each have five seconds to leave as the app stops. The rest is
        // room for a busy computer.
        private static readonly TimeSpan LongestTimeToStop = TimeSpan.FromSeconds(16);

        // Far less than the ten seconds the exporter waits for an answer.
        private static readonly TimeSpan LongestTimeForTheLines = TimeSpan.FromSeconds(3);

        [Test]
        public async Task Line_ArrivesOnceWithAllItCarriesOnAzureAndTheNameOfItsRequest_WhenItIsWrittenInARequest()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            var traceId = ActivityTraceId.CreateRandom();

            ReceivedSpan requestSpan = null;

            await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = OutgoingCallsRouteMock.AddTo(NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()));

                using var client = app.CreateClient();

                using var call = NodeCollectorTraceTests.ACallInTrace(traceId, OutgoingCallsRouteMock.RouteWithAnId + GatewayQuery);

                call.Headers.Add(CorrelationIdHeader, ACorrelationId);

                using var reply = await client.SendAsync(call);

                // Read before the app closes: its span is made when the request is over.
                requestSpan = await collector.WaitForSpanAsync(traceId, span => span.Kind == ActivityKind.Server);
            });

            // The logger has closed, so every line has been sent.
            var lines = collector.LinesReceived.Where(line => line.TraceId == traceId.ToHexString()).ToArray();

            var line = lines.Single(line => line.Text == OutgoingCallsRouteMock.LineText);

            await Assert.That(line.SeverityNumber).IsEqualTo(InformationLevel);
            await Assert.That(line.SpanId.Length).IsEqualTo(16);
            await Assert.That(line.AppAttributes[ServiceNameAttribute]).IsEqualTo(AppName);
            await Assert.That(line.AppAttributes[Startup.DeploymentEnvironmentAttribute]).IsEqualTo(EnvironmentName);
            await Assert.That(line.Attributes["CorrelationId"]).IsEqualTo(ACorrelationId);
            await Assert.That(line.Attributes["SourceContext"]).IsEqualTo(typeof(OutgoingCallsRouteMock).FullName);
            await Assert.That(line.Attributes["OrderId"]).IsEqualTo("42");
            await Assert.That(line.Attributes["MessageTemplate"]).IsEqualTo("Reading order {OrderId}.");
            await Assert.That(line.Attributes["RequestOperation"]).IsEqualTo(NameOfTheRequest);
            await Assert.That(requestSpan.Attributes["RequestOperation"]).IsEqualTo(NameOfTheRequest);

            // The line the request log writes once the call is answered.
            var requestLine = lines.Single(line => line.Attributes.ContainsKey("StatusCode"));

            await Assert.That(requestLine.Attributes["RequestMethod"]).IsEqualTo("GET");
            await Assert.That(requestLine.Attributes["RequestPath"]).IsEqualTo("/v1/orders/42");
            await Assert.That(requestLine.Attributes["StatusCode"]).IsEqualTo("200");
            await Assert.That(requestLine.Attributes.ContainsKey("Elapsed")).IsTrue();
            await Assert.That(requestLine.Attributes["CorrelationId"]).IsEqualTo(ACorrelationId);
            await Assert.That(requestLine.Attributes["RequestOperation"]).IsEqualTo(NameOfTheRequest);

            // The line about the call that failed, with its exception in OpenTelemetry's own names.
            var errorLine = lines.Single(line => line.Text == OutgoingCallsRouteMock.ErrorLineText);

            await Assert.That(errorLine.SeverityNumber).IsEqualTo(ErrorLevel);
            await Assert.That(errorLine.Attributes["exception.type"]).IsEqualTo("System.Net.Http.HttpRequestException");
            await Assert.That(errorLine.Attributes["exception.message"]).Contains("127.0.0.1:9");
            await Assert.That(errorLine.Attributes["exception.stacktrace"]).Contains(nameof(OutgoingCallsRouteMock.CallAServiceAsync));
            await Assert.That(errorLine.Attributes["RequestOperation"]).IsEqualTo(NameOfTheRequest);

            // The route writes a debug line too, below the lowest level the app's settings keep.
            await Assert.That(lines.Count(line => line.SeverityNumber < InformationLevel)).IsEqualTo(0);

            var valuesWithTheQuery = lines.SelectMany(line => line.Attributes.Values.Append(line.Text)).Count(value => value.Contains("Key=", StringComparison.Ordinal));

            await Assert.That(valuesWithTheQuery).IsEqualTo(0);
        }

        // The Logs page reads a line's names and texts the same way on both clouds, so they are
        // compared with what the Application Insights sink makes of the same line.
        [Test]
        public async Task Line_HasTheTextAndTheNamesAndValuesItHasOnAzure_WhateverKindOfValueItHolds()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            var lines = new LogSinkMock();

            using (var log = new LoggerConfiguration()
                .WriteTo.Sink(lines)
                .WriteTo.Sink(new NodeCollectorLogSink(collector.Address))
                .CreateLogger())
            {
                log.Information(
                    "{Text} {Whole} {Broken} {Yes} {Nothing} {Id} {At} {Day} {Money} {List} {@Object}",
                    "a \"quoted\" text",
                    42,
                    1.5,
                    true,
                    null,
                    Guid.Empty,
                    new DateTimeOffset(2026, 12, 24, 1, 2, 3, TimeSpan.Zero),
                    DayOfWeek.Friday,
                    9.99m,
                    new[] { 1, 2 },
                    new { Name = "order", Lines = 2 }
                );
            }

            var onAzure = TelemetryConverter.Traces.Convert(lines.LinesWritten.Single(), null).OfType<TraceTelemetry>().Single();

            var onAws = collector.LinesReceived.Single();

            await Assert.That(onAws.Text).IsEqualTo(onAzure.Message);
            await Assert.That(Written(onAws.Attributes)).IsEqualTo(Written(onAzure.Properties));
        }

        // The Logs page tells an error from a warning by OpenTelemetry's number of the level.
        [Test]
        [Arguments(LogEventLevel.Verbose, 1)]
        [Arguments(LogEventLevel.Debug, 5)]
        [Arguments(LogEventLevel.Information, 9)]
        [Arguments(LogEventLevel.Warning, 13)]
        [Arguments(LogEventLevel.Error, 17)]
        [Arguments(LogEventLevel.Fatal, 21)]
        public async Task Line_ArrivesAtTheLevelItIsWrittenAt_WhenTheAppsSettingsKeepThatLevel(LogEventLevel level, int expectedNumber)
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            using (var log = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.Sink(new NodeCollectorLogSink(collector.Address))
                .CreateLogger())
            {
                log.Write(level, LineOfATest);
            }

            await Assert.That(collector.LinesReceived.Single().SeverityNumber).IsEqualTo(expectedNumber);
        }

        [Test]
        public async Task LineAndCalls_CarryTheHealthAddressAndTheHealthCallHasNoSpan_WhenTheyAreMadeWhileAHealthCallIsAnswered()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            var traceId = ActivityTraceId.CreateRandom();

            await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = WithAStepBeforeRouting(
                    NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()),
                    async () => { },
                    async () =>
                    {
                        Log.Information(LineOfATest);

                        using var client = new HttpClient();

                        await Assert.ThrowsAsync<HttpRequestException>(() => OutgoingCallsRouteMock.CallAServiceAsync(client));

                        await OutgoingCallsRouteMock.CallADatabaseAsync();
                    }
                );

                using var client = app.CreateClient();

                using var reply = await client.SendAsync(NodeCollectorTraceTests.ACallInTrace(traceId, HealthAddress));
            });

            var line = collector.LinesReceived.Single(line => line.TraceId == traceId.ToHexString() && line.Text == LineOfATest);

            // The app has stopped, so the spans of both calls have been sent.
            var spans = collector.SpansReceived.Where(span => span.TraceId == traceId.ToHexString()).ToArray();

            await Assert.That(line.Attributes["RequestOperation"]).IsEqualTo("GET /health/live");
            await Assert.That(spans.Count(span => span.Kind == ActivityKind.Server)).IsEqualTo(0);
            await Assert.That(spans.Count(span => span.Kind == ActivityKind.Client)).IsEqualTo(2);
            await Assert.That(spans.All(span => span.Attributes["RequestOperation"] == "GET /health/live")).IsTrue();
        }

        [Test]
        public async Task Line_ArrivesWithoutANameOfARequest_WhenItIsWrittenOutsideARequestOrBeforeItsRouteIsKnownOrAfterItIsOver()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            var traceId = ActivityTraceId.CreateRandom();

            var requestIsOver = new TaskCompletionSource();

            var workTheRequestStarted = Task.CompletedTask;

            async Task WriteALineOnceTheRequestIsOver()
            {
                await requestIsOver.Task;

                Log.Information(LateLine);
            }

            await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                // The test runner has a trace of its own for each test, which an app has not.
                Activity.Current = null;

                Log.Information(LineOfATest);

                using var factory = new WebApplicationFactory<Program>();

                using var app = WithAStepBeforeRouting(
                    NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()),
                    async () => Log.Information(LineBeforeTheRoute),
                    async () => workTheRequestStarted = WriteALineOnceTheRequestIsOver()
                );

                using var client = app.CreateClient();

                using var reply = await client.SendAsync(NodeCollectorTraceTests.ACallInTrace(traceId, "v1/hello"));

                // Its span is sent when the request is over.
                await collector.WaitForSpanAsync(traceId, span => span.Kind == ActivityKind.Server);

                requestIsOver.SetResult();

                await workTheRequestStarted;
            });

            var lineOutsideARequest = collector.LinesReceived.Single(line => line.Text == LineOfATest);

            var lineBeforeTheRoute = collector.LinesReceived.Single(line => line.Text == LineBeforeTheRoute);

            var lineAfterTheRequest = collector.LinesReceived.Single(line => line.Text == LateLine);

            await Assert.That(lineOutsideARequest.TraceId).IsEqualTo(string.Empty);
            await Assert.That(lineOutsideARequest.Attributes.ContainsKey("RequestOperation")).IsFalse();
            await Assert.That(lineBeforeTheRoute.TraceId).IsNotEqualTo(string.Empty);
            await Assert.That(lineBeforeTheRoute.Attributes.ContainsKey("RequestOperation")).IsFalse();
            await Assert.That(lineAfterTheRequest.TraceId).IsEqualTo(traceId.ToHexString());
            await Assert.That(lineAfterTheRequest.Attributes.ContainsKey("RequestOperation")).IsFalse();
        }

        // The node collector refuses a call over 4 MB whole. The library sends 512 lines in one
        // call by itself, and with stacks this long that would be about 20 MB.
        [Test]
        public async Task EveryErrorLine_ArrivesWithItsStackCut_WhenABurstOfErrorsHasLongStacks()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            await RunWithTheAppsLogger(collector.Address.ToString(), () =>
            {
                for (var error = 0; error < ErrorsInABurst; error++)
                {
                    Log.Error(new LongStackExceptionMock("The order was not read."), "Error {Number} of a burst.", error);
                }

                return Task.CompletedTask;
            });

            var lines = collector.LinesReceived.Where(line => line.Attributes.ContainsKey("Number")).ToArray();

            var stack = lines[0].Attributes["exception.stacktrace"];

            await Assert.That(collector.ExportsRefused).IsEqualTo(0);
            await Assert.That(lines.Length).IsEqualTo(ErrorsInABurst);
            await Assert.That(lines.Select(line => line.Attributes["Number"]).Distinct().Count()).IsEqualTo(ErrorsInABurst);
            await Assert.That(collector.RecordsInEachCall.Max()).IsLessThanOrEqualTo(50);
            await Assert.That(Encoding.UTF8.GetByteCount(stack)).IsEqualTo(32_768);
            await Assert.That(stack.EndsWith("[cut]", StringComparison.Ordinal)).IsTrue();
        }

        [Test]
        public async Task Line_IsSentWithItsTextAndItsValuesCut_WhenTheyAreTooLong()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            await RunWithTheAppsLogger(collector.Address.ToString(), () =>
            {
                Log.Information("{Note}", new string('n', 40_000));

                return Task.CompletedTask;
            });

            var line = collector.LinesReceived.Single(line => line.Attributes.ContainsKey("Note"));

            await Assert.That(Encoding.UTF8.GetByteCount(line.Text)).IsEqualTo(32_768);
            await Assert.That(line.Text.EndsWith("[cut]", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Encoding.UTF8.GetByteCount(line.Attributes["Note"])).IsEqualTo(4_096);
            await Assert.That(line.Attributes["Note"].EndsWith("[cut]", StringComparison.Ordinal)).IsTrue();
        }

        // A call that holds a text that is not valid UTF-8 is refused whole, with every line in it,
        // so one broken character from outside could lose the lines sent beside it.
        [Test]
        public async Task EveryLineOfACall_ArrivesWithOnlyTheBrokenCharacterReplaced_WhenOneOfThemHoldsHalfOfACharacter()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            using (var log = new LoggerConfiguration().WriteTo.Sink(new NodeCollectorLogSink(collector.Address)).CreateLogger())
            {
                log.Information(LineBeforeTheBrokenOne);

                log.Error(new InvalidOperationException(BrokenText), "Reading {Note}.", BrokenText);

                log.Information(LineAfterTheBrokenOne);
            }

            var lines = collector.LinesReceived.ToArray();

            await Assert.That(collector.ExportsRefused).IsEqualTo(0);
            await Assert.That(collector.RecordsInEachCall.Single()).IsEqualTo(3);
            await Assert.That(lines[0].Text).IsEqualTo(LineBeforeTheBrokenOne);
            await Assert.That(lines[1].Text).IsEqualTo("Reading " + BrokenTextAsItArrives + ".");
            await Assert.That(lines[1].Attributes["Note"]).IsEqualTo(BrokenTextAsItArrives);
            await Assert.That(lines[1].Attributes["exception.message"]).IsEqualTo(BrokenTextAsItArrives);
            await Assert.That(lines[1].Attributes["exception.stacktrace"]).Contains(BrokenTextAsItArrives);
            await Assert.That(lines[2].Text).IsEqualTo(LineAfterTheBrokenOne);
        }

        // Over the app's own web server, which is what reads the address of a call in a pod.
        [Test]
        public async Task LinesAndSpans_AllArrive_WhenTheAddressCalledAndASpansValuesHoldABrokenCharacter()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = WithAStepBeforeRouting(
                    NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()),
                    () =>
                    {
                        Activity.Current.SetTag("order.note", BrokenText);

                        Activity.Current.AddException(new InvalidOperationException(BrokenText));

                        return Task.CompletedTask;
                    },
                    () => Task.CompletedTask
                );

                app.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));

                using var client = app.CreateClient();

                Log.Information(LineBeforeTheBrokenOne);

                using var reply = await client.GetAsync(AddressWithABrokenCharacter);

                Log.Information(LineAfterTheBrokenOne);
            });

            // The logger and the spans belong to the whole process, so the line and the span of this
            // call are found by its address, which no other test calls.
            var requestLine = collector.LinesReceived.Single(line =>
                line.Attributes.ContainsKey("StatusCode") && line.Attributes.GetValueOrDefault("RequestPath") == AddressWithABrokenCharacter);

            var requestSpan = collector.SpansReceived.Single(span =>
                span.Kind == ActivityKind.Server && span.Attributes.GetValueOrDefault("url.path") == AddressWithABrokenCharacter);

            await Assert.That(collector.ExportsRefused).IsEqualTo(0);
            await Assert.That(collector.LinesReceived.Count(line => line.Text is LineBeforeTheBrokenOne or LineAfterTheBrokenOne)).IsEqualTo(2);
            await Assert.That(requestLine.Attributes["RequestOperation"]).IsEqualTo("GET");
            await Assert.That(requestSpan.Attributes["order.note"]).IsEqualTo(BrokenTextAsItArrives);
            await Assert.That(requestSpan.Events.Single()["exception.message"]).IsEqualTo(BrokenTextAsItArrives);
        }

        [Test]
        public async Task CallsAndTheStop_NeverWaitForTheNodeCollector_WhenItNeverAnswers()
        {
            await using var collector = await NodeCollectorMock.StartAsync(neverAnswers: true);

            var replies = new List<HttpStatusCode>();

            var timeForTheCalls = new Stopwatch();

            var timeToStop = new Stopwatch();

            await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = OutgoingCallsRouteMock.AddTo(NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()));

                using var client = app.CreateClient();

                using var firstReply = await client.GetAsync(OutgoingCallsRouteMock.Route);

                await collector.WaitForAnExportHeldAsync();

                timeForTheCalls.Start();

                // More lines than the exporter holds, so its queue is full and it drops the rest.
                for (var line = 0; line < 3_000; line++)
                {
                    Log.Information(LineOfATest);
                }

                for (var call = 0; call < 20; call++)
                {
                    using var reply = await client.GetAsync(OutgoingCallsRouteMock.Route);

                    replies.Add(reply.StatusCode);
                }

                timeForTheCalls.Stop();

                timeToStop.Start();
            });

            timeToStop.Stop();

            await Assert.That(replies.Count(status => status == HttpStatusCode.OK)).IsEqualTo(20);
            await Assert.That(timeForTheCalls.Elapsed).IsLessThan(LongestTimeForTheLines);
            await Assert.That(timeToStop.Elapsed).IsLessThan(LongestTimeToStop);
        }

        // A send that fails would otherwise make a line, whose send would fail and make a line.
        [Test]
        public async Task FailedSends_MakeNoLineInTheAppsLog_WhenNothingAnswersAtTheNodeCollectorsAddress()
        {
            var collector = await NodeCollectorMock.StartAsync();

            var address = collector.Address;

            // Nothing listens at its address from here on.
            await collector.DisposeAsync();

            var lines = new LogSinkMock();

            var appLog = Log.Logger;

            var log = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.Sink(lines)
                .WriteTo.Sink(new NodeCollectorLogSink(address))
                .CreateLogger();

            Log.Logger = log;

            try
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = NodeCollectorTraceTests.WithNodeCollector(factory, address.ToString());

                using var client = app.CreateClient();

                using var reply = await client.GetAsync("v1/hello");

                await app.DisposeAsync();
            }
            finally
            {
                Log.Logger = appLog;

                await log.DisposeAsync();
            }

            var linesAboutTheSends = lines.LinesWritten
                .Select(line => line.RenderMessage() + line.Properties.GetValueOrDefault("SourceContext") + line.Exception)
                .Where(line => line.Contains(address.Port.ToString(), StringComparison.Ordinal) || line.Contains("OpenTelemetry", StringComparison.Ordinal))
                .ToArray();

            await Assert.That(lines.LinesWritten.Count).IsGreaterThan(0);
            await Assert.That(string.Join("\n", linesAboutTheSends)).IsEqualTo(string.Empty);
        }

        [Test]
        public async Task LogFile_KeepsItsLinesWithoutTheNameOfTheRequest_WhenTheLinesAlsoGoToTheNodeCollector()
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            var written = await RunWithTheAppsLogger(collector.Address.ToString(), async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = OutgoingCallsRouteMock.AddTo(NodeCollectorTraceTests.WithNodeCollector(factory, collector.Address.ToString()));

                using var client = app.CreateClient();

                using var reply = await client.GetAsync(OutgoingCallsRouteMock.RouteWithAnId);
            });

            await Assert.That(written).Contains("Reading order {OrderId}.");
            await Assert.That(written).DoesNotContain("RequestOperation");
        }

        // With no address the app is as it was: its logger sends nothing to a collector, and its
        // requests are named only by Application Insights, in its own words.
        [Test]
        public async Task AppAndItsRecords_AreAsTheyWereOnAzure_WhenTheShardNamesNoNodeCollector()
        {
            var channel = new TelemetryChannelMock();

            var traceId = ActivityTraceId.CreateRandom();

            var requestAttributes = new List<string>();

            using var recorder = new ActivityListener
            {
                ShouldListenTo = _ => true,
                ActivityStopped = span => requestAttributes.AddRange(span.TraceId == traceId ? span.TagObjects.Select(tag => tag.Key) : []),
            };

            ActivitySource.AddActivityListener(recorder);

            var written = await RunWithTheAppsLogger(null, async () =>
            {
                using var factory = new WebApplicationFactory<Program>();

                using var app = OutgoingCallsRouteMock.AddTo(QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(factory, channel));

                using var client = app.CreateClient();

                using var reply = await client.SendAsync(NodeCollectorTraceTests.ACallInTrace(traceId, OutgoingCallsRouteMock.RouteWithAnId));

                await channel.WaitForRecordAsync<RequestTelemetry>(sent => sent.Context.Operation.Id == traceId.ToHexString());
            });

            var record = await channel.WaitForRecordAsync<RequestTelemetry>(sent => sent.Context.Operation.Id == traceId.ToHexString());

            await Assert.That(record.Name).IsEqualTo("GET OutgoingCallsRouteMock/Call [id/version]");
            await Assert.That(record.Properties.ContainsKey("RequestOperation")).IsFalse();
            await Assert.That(requestAttributes.Contains("RequestOperation")).IsFalse();
            await Assert.That(written).Contains("Reading order {OrderId}.");
        }

        // The warning is true only when the lines go nowhere else. It is written in a deployed
        // environment alone, whose name is one for the whole process, so this test runs by itself.
        [Test]
        [NotInParallel]
        [Arguments(true, 0)]
        [Arguments(false, 1)]
        public async Task Logger_WarnsThatTheEnvironmentHasNoLogStore_OnlyWhenTheShardNamesNoNodeCollector(bool shardNamesOne, int expectedWarnings)
        {
            await using var collector = await NodeCollectorMock.StartAsync();

            string written;

            Environment.SetEnvironmentVariable(CommonLibrary.Constants.EnvironmentVariable, "Staging");

            try
            {
                written = await RunWithTheAppsLogger(shardNamesOne ? collector.Address.ToString() : null, () => Task.CompletedTask);
            }
            finally
            {
                TestSessionSetUp.RunTheAppInTheDevelopmentEnvironment();
            }

            var warnings = written.Split('\n').Count(line => line.Contains(NoLogStoreWarning, StringComparison.Ordinal));

            await Assert.That(warnings).IsEqualTo(expectedWarnings);
        }

        // Runs what is given while the process's logger is the app's own, built from its settings
        // with the given address, then closes the logger as the app does when it stops. Answers
        // what the logger wrote to its JSON log file, which is kept in a folder of its own. The
        // console is left out: a burst of long stacks would fill the test's own output.
        private static async Task<string> RunWithTheAppsLogger(string address, Func<Task> run)
        {
            var folder = Directory.CreateTempSubdirectory();

            var appLog = Log.Logger;

            try
            {
                LoggingConfigurations.GetLogger(SettingsWith(address, folder.FullName));

                try
                {
                    await run();
                }
                finally
                {
                    await Log.CloseAndFlushAsync();
                }

                return string.Concat(folder.GetFiles("*.json").Select(file => File.ReadAllText(file.FullName)));
            }
            finally
            {
                Log.Logger = appLog;

                folder.Delete(recursive: true);
            }
        }

        private static IConfiguration SettingsWith(string address, string logFolder)
        {
            var settings = new Dictionary<string, string>
            {
                [Startup.NodeCollectorEndpointSetting] = address,
                ["Serilog:WriteTo:0:Args:restrictedToMinimumLevel"] = nameof(LogEventLevel.Fatal),
                ["Serilog:WriteTo:1:Args:path"] = Path.Combine(logFolder, "log-.log"),
                ["Serilog:WriteTo:2:Args:path"] = Path.Combine(logFolder, "log-.json"),

                // An app made from the template has a log store in its settings, which no test may
                // send to.
                ["Monitoring:AzureApplicationConnectionString"] = string.Empty,
            };

            return new ConfigurationBuilder()
                .AddConfiguration(Startup.BuildConfiguration())
                .AddInMemoryCollection(settings)
                .Build();
        }

        // The app the given factory starts, with a step ahead of its own that does one thing before
        // the route of a call is looked for, and another once the reply starts, while the call is
        // being answered.
        private static WebApplicationFactory<Program> WithAStepBeforeRouting(
            WebApplicationFactory<Program> factory,
            Func<Task> beforeRouting,
            Func<Task> whileAnswering
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<IStartupFilter>(new FirstStepMock(beforeRouting, whileAnswering))
                )
            );
        }

        // Every name and value, one per line, in the order of their names.
        private static string Written(IEnumerable<KeyValuePair<string, string>> attributes)
        {
            return string.Join(
                "\n",
                attributes.OrderBy(attribute => attribute.Key, StringComparer.Ordinal).Select(attribute => $"{attribute.Key}: {attribute.Value}")
            );
        }
    }
}
