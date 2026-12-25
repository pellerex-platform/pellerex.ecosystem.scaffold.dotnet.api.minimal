using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in for the node collector of the shard the app runs on, given to the apps
    /// <see cref="NodeCollectorTraceTests"/> and <see cref="NodeCollectorLineTests"/> start. It
    /// takes what the app's exporters send the way the node collector does, over OTLP gRPC: HTTP/2
    /// without TLS, on a port of its own on this computer, the export calls of OTLP's trace service
    /// and log service only. It keeps each span and log line it is sent, with the attributes of the
    /// app that sent it, for the test to read, and answers that they were taken. A call over 4 MB
    /// it refuses whole, as the node collector does, and keeps nothing of it. So it does with a
    /// call that holds a text that is not valid UTF-8, which protobuf does not allow. One that
    /// never answers holds each export call until it is disposed, as a collector that has stopped
    /// answering would.
    /// <code>
    ///   an exporter of the app sends a batch of spans or lines: one gRPC message, over HTTP/2
    ///        |
    ///   this stand-in reads the message's protobuf fields: the app's attributes, then each record
    ///        |
    ///   it keeps the records and answers with an empty reply and gRPC status 0, refuses a message
    ///   over 4 MB with gRPC status 8 and one it cannot read with gRPC status 13, or never answers
    /// </code>
    /// Its own server makes its activities under a name of its own, so the app's recorders, which
    /// listen to every ASP.NET Core server in the process, never record the export calls it takes.
    /// </summary>
    public sealed class NodeCollectorMock : IAsyncDisposable
    {
        /// <summary>
        /// The address of the export call of OTLP's trace service, as gRPC names it.
        /// </summary>
        public const string TraceExportAddress = "/opentelemetry.proto.collector.trace.v1.TraceService/Export";

        /// <summary>
        /// The address of the export call of OTLP's log service, as gRPC names it.
        /// </summary>
        public const string LineExportAddress = "/opentelemetry.proto.collector.logs.v1.LogsService/Export";

        /// <summary>
        /// The largest message the node collector takes: 4 MB, the default of a gRPC server.
        /// </summary>
        public const int LargestMessageInBytes = 4 * 1024 * 1024;

        private const string GrpcContentType = "application/grpc";
        private const string GrpcStatusTrailer = "grpc-status";
        private const string GrpcStatusOk = "0";
        private const string GrpcStatusMessageTooLarge = "8";
        private const string GrpcStatusMessageUnreadable = "13";

        // A gRPC message is framed by one byte that says whether it is compressed and four that
        // give its length.
        private const int GrpcFrameHeaderLength = 5;

        // The name the stand-in's own server makes its activities under, which no recorder of the
        // app listens to.
        private const string OwnActivityName = "RepoUniquePascalIdentifier.UnitTests.NodeCollectorMock";

        // The fields of OTLP's messages the stand-in reads (opentelemetry/proto, trace, logs and
        // common). A message of spans and one of lines are built the same way: the records of each
        // app, then those of each of its recorders.
        private const int RequestAppRecordsField = 1;
        private const int AppRecordsAppField = 1;
        private const int AppRecordsRecorderRecordsField = 2;
        private const int AppAttributesField = 1;
        private const int RecorderRecordsRecordsField = 2;
        private const int SpanTraceIdField = 1;
        private const int SpanNameField = 5;
        private const int SpanKindField = 6;
        private const int SpanAttributesField = 9;
        private const int SpanEventsField = 11;
        private const int SpanStatusField = 15;
        private const int SpanEventAttributesField = 3;
        private const int StatusTextField = 2;
        private const int LineSeverityNumberField = 2;
        private const int LineTextField = 5;
        private const int LineAttributesField = 6;
        private const int LineTraceIdField = 9;
        private const int LineSpanIdField = 10;
        private const int KeyValueKeyField = 1;
        private const int KeyValueValueField = 2;
        private const int AnyValueStringField = 1;
        private const int AnyValueBoolField = 2;
        private const int AnyValueIntField = 3;
        private const int AnyValueDoubleField = 4;

        // The wire types of protobuf's fields.
        private const ulong VarintWireType = 0;
        private const ulong Fixed64WireType = 1;
        private const ulong LengthDelimitedWireType = 2;
        private const ulong Fixed32WireType = 5;

        // The exporter sends a batch once its wait between batches is over, so a test may read the
        // reply before the span arrives. It waits for a span this long at most.
        private static readonly TimeSpan LongestWaitForASpan = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan PauseBetweenLooks = TimeSpan.FromMilliseconds(50);

        // Reads a text and fails on one that is not valid UTF-8, where Encoding.UTF8 would put a
        // replacement character in its place and hide it.
        private static readonly UTF8Encoding OnlyValidUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly ConcurrentQueue<ReceivedSpan> spansReceived = new();
        private readonly ConcurrentQueue<ReceivedLine> linesReceived = new();
        private readonly ConcurrentQueue<int> recordsInEachCall = new();
        private readonly ConcurrentQueue<string> contentTypesReceived = new();
        private readonly CancellationTokenSource stopping = new();
        private readonly bool neverAnswers;
        private WebApplication server;
        private int exportsHeld;
        private int exportsRefused;
        private bool disposed;

        private NodeCollectorMock(bool neverAnswers)
        {
            this.neverAnswers = neverAnswers;
        }

        /// <summary>
        /// The stand-in's address, the one the shard would name in OTEL_EXPORTER_OTLP_ENDPOINT.
        /// </summary>
        public Uri Address { get; private set; }

        /// <summary>
        /// The content type of each export call taken so far: gRPC's for every call the exporter
        /// makes over gRPC.
        /// </summary>
        public IReadOnlyCollection<string> ContentTypesReceived => this.contentTypesReceived.ToArray();

        /// <summary>
        /// The spans kept so far.
        /// </summary>
        public IReadOnlyCollection<ReceivedSpan> SpansReceived => this.spansReceived.ToArray();

        /// <summary>
        /// The log lines kept so far.
        /// </summary>
        public IReadOnlyCollection<ReceivedLine> LinesReceived => this.linesReceived.ToArray();

        /// <summary>
        /// How many spans or lines each export call taken so far held.
        /// </summary>
        public IReadOnlyCollection<int> RecordsInEachCall => this.recordsInEachCall.ToArray();

        /// <summary>
        /// The export calls refused so far, because their message was over 4 MB or held a text that
        /// is not valid UTF-8.
        /// </summary>
        public int ExportsRefused => Volatile.Read(ref this.exportsRefused);

        /// <summary>
        /// The export calls a stand-in that never answers is holding now.
        /// </summary>
        public int ExportsHeld => Volatile.Read(ref this.exportsHeld);

        /// <summary>
        /// Starts a stand-in on a free port of this computer, one that answers each export call, or,
        /// with <paramref name="neverAnswers"/>, one that holds each until it is disposed.
        /// </summary>
        public static async Task<NodeCollectorMock> StartAsync(bool neverAnswers = false)
        {
            var collector = new NodeCollectorMock(neverAnswers);

            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());

            builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2)
            );

            builder.Services.AddSingleton(new ActivitySource(OwnActivityName));
            builder.Services.AddSingleton(new DiagnosticListener(OwnActivityName));

            collector.server = builder.Build();

            collector.server.Run(collector.TakeExportAsync);

            await collector.server.StartAsync();

            collector.Address = new Uri(
                collector.server.Services
                    .GetRequiredService<IServer>()
                    .Features.Get<IServerAddressesFeature>()
                    .Addresses.First()
            );

            return collector;
        }

        /// <summary>
        /// The first span of the given trace that <paramref name="isTheSpan"/> picks, looked for
        /// until it arrives. When fifteen seconds pass without it, the wait fails and says what did
        /// arrive. A request's own span is made when the request ends, which is after its reply, and
        /// the server WebApplicationFactory runs in memory does not wait for that when the app stops:
        /// a test waits for the span before it closes the app.
        /// </summary>
        public async Task<ReceivedSpan> WaitForSpanAsync(ActivityTraceId traceId, Func<ReceivedSpan, bool> isTheSpan)
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForASpan;

            while (true)
            {
                var span = this.spansReceived.FirstOrDefault(received => received.TraceId == traceId.ToHexString() && isTheSpan(received));

                if (span.IsFull())
                {
                    return span;
                }

                if (DateTime.UtcNow >= waitEndsAt)
                {
                    throw new TimeoutException(this.DescribeWhatArrived(traceId.ToHexString()));
                }

                await Task.Delay(PauseBetweenLooks);
            }
        }

        /// <summary>
        /// Whether a stand-in that never answers is holding an export call, looked for until one
        /// arrives or fifteen seconds have passed.
        /// </summary>
        public async Task<bool> WaitForAnExportHeldAsync()
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForASpan;

            while (this.ExportsHeld == 0 && DateTime.UtcNow < waitEndsAt)
            {
                await Task.Delay(PauseBetweenLooks);
            }

            return this.ExportsHeld > 0;
        }

        /// <summary>
        /// Lets go of the export calls it holds and stops. A second call does nothing.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;

            await this.stopping.CancelAsync();

            await this.server.StopAsync();

            await this.server.DisposeAsync();

            this.stopping.Dispose();
        }

        // Keeps the records of an export call and answers it, refuses it when it is too large or
        // cannot be read, or holds it until the stand-in stops.
        private async Task TakeExportAsync(HttpContext context)
        {
            var isOfLines = context.Request.Path == LineExportAddress;

            if (!isOfLines && context.Request.Path != TraceExportAddress)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;

                return;
            }

            this.contentTypesReceived.Enqueue(context.Request.ContentType);

            using var body = new MemoryStream();

            await context.Request.Body.CopyToAsync(body, context.RequestAborted);

            if (body.Length - GrpcFrameHeaderLength > LargestMessageInBytes)
            {
                this.Refuse(context, GrpcStatusMessageTooLarge);

                return;
            }

            try
            {
                if (isOfLines)
                {
                    this.Keep(ReadRecords(body.ToArray(), ReadLine), this.linesReceived);
                }
                else
                {
                    this.Keep(ReadRecords(body.ToArray(), ReadSpan), this.spansReceived);
                }
            }
            catch (DecoderFallbackException)
            {
                this.Refuse(context, GrpcStatusMessageUnreadable);

                return;
            }

            if (this.neverAnswers)
            {
                await this.HoldUntilStoppedAsync(context.RequestAborted);

                return;
            }

            context.Response.ContentType = GrpcContentType;

            await context.Response.Body.WriteAsync(new byte[GrpcFrameHeaderLength], context.RequestAborted);

            context.Response.AppendTrailer(GrpcStatusTrailer, GrpcStatusOk);
        }

        // The words a wait for a span of the given trace fails with.
        private string DescribeWhatArrived(string traceId)
        {
            var spansOfTheTrace = this.SpansReceived.Where(span => span.TraceId == traceId).Select(span => $"{span.Kind} {span.Name}").ToArray();

            var linesOfTheTrace = this.LinesReceived.Count(line => line.TraceId == traceId);

            return $"The span did not arrive within {LongestWaitForASpan.TotalSeconds} seconds. "
                + $"Of its trace arrived: {spansOfTheTrace.Length} spans [{string.Join(", ", spansOfTheTrace)}] and {linesOfTheTrace} lines. "
                + $"In all arrived: {this.SpansReceived.Count} spans and {this.LinesReceived.Count} lines, in {this.RecordsInEachCall.Count} export calls. "
                + $"Export calls refused: {this.ExportsRefused}, held: {this.ExportsHeld}.";
        }

        private void Refuse(HttpContext context, string grpcStatus)
        {
            Interlocked.Increment(ref this.exportsRefused);

            context.Response.ContentType = GrpcContentType;

            context.Response.Headers[GrpcStatusTrailer] = grpcStatus;
        }

        private async Task HoldUntilStoppedAsync(CancellationToken callEnded)
        {
            Interlocked.Increment(ref this.exportsHeld);

            using var holdEnds = CancellationTokenSource.CreateLinkedTokenSource(callEnded, this.stopping.Token);

            try
            {
                await Task.Delay(Timeout.Infinite, holdEnds.Token);
            }
            catch (OperationCanceledException)
            {
                // The stand-in stopped, or the exporter gave up on the call.
            }
            finally
            {
                Interlocked.Decrement(ref this.exportsHeld);
            }
        }

        private void Keep<T>(List<T> records, ConcurrentQueue<T> received)
        {
            this.recordsInEachCall.Enqueue(records.Count);

            foreach (var record in records)
            {
                received.Enqueue(record);
            }
        }

        // The spans or lines of each gRPC message in the body, with the attributes of the app that
        // sent them.
        private static List<T> ReadRecords<T>(byte[] body, Func<ReadOnlyMemory<byte>, IReadOnlyDictionary<string, string>, T> readRecord)
        {
            var records = new List<T>();

            for (var frame = 0; frame + GrpcFrameHeaderLength <= body.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(frame + 1, 4));

                var message = body.AsMemory(frame + GrpcFrameHeaderLength, length);

                foreach (var appRecords in Fields(message, RequestAppRecordsField))
                {
                    var appAttributes = Fields(appRecords, AppRecordsAppField)
                        .Select(app => ReadAttributes(Fields(app, AppAttributesField)))
                        .FirstOrDefault() ?? new Dictionary<string, string>();

                    foreach (var recorderRecords in Fields(appRecords, AppRecordsRecorderRecordsField))
                    {
                        foreach (var record in Fields(recorderRecords, RecorderRecordsRecordsField))
                        {
                            records.Add(readRecord(record, appAttributes));
                        }
                    }
                }

                frame += GrpcFrameHeaderLength + length;
            }

            return records;
        }

        private static ReceivedSpan ReadSpan(ReadOnlyMemory<byte> span, IReadOnlyDictionary<string, string> appAttributes)
        {
            var fields = ReadFields(span);

            // OTLP counts span kinds from 1 for internal, where .NET counts them from 0.
            var otlpKind = fields.Where(field => field.Number == SpanKindField).Select(field => (int)field.Varint).FirstOrDefault();

            return new ReceivedSpan(
                Convert.ToHexStringLower(fields.First(field => field.Number == SpanTraceIdField).Bytes.Span),
                Text(fields.FirstOrDefault(field => field.Number == SpanNameField)),
                otlpKind > 0 ? (ActivityKind)(otlpKind - 1) : ActivityKind.Internal,
                ReadAttributes(fields.Where(field => field.Number == SpanAttributesField).Select(field => field.Bytes)),
                fields
                    .Where(field => field.Number == SpanEventsField)
                    .Select(spanEvent => ReadAttributes(Fields(spanEvent.Bytes, SpanEventAttributesField)))
                    .ToArray(),
                fields
                    .Where(field => field.Number == SpanStatusField)
                    .Select(status => Text(ReadFields(status.Bytes).FirstOrDefault(field => field.Number == StatusTextField)))
                    .FirstOrDefault(),
                appAttributes
            );
        }

        private static ReceivedLine ReadLine(ReadOnlyMemory<byte> line, IReadOnlyDictionary<string, string> appAttributes)
        {
            var fields = ReadFields(line);

            return new ReceivedLine(
                fields.Where(field => field.Number == LineTextField).Select(field => Text(ReadFields(field.Bytes).FirstOrDefault())).FirstOrDefault(),
                fields.Where(field => field.Number == LineSeverityNumberField).Select(field => (int)field.Varint).FirstOrDefault(),
                Convert.ToHexStringLower(fields.FirstOrDefault(field => field.Number == LineTraceIdField).Bytes.Span),
                Convert.ToHexStringLower(fields.FirstOrDefault(field => field.Number == LineSpanIdField).Bytes.Span),
                ReadAttributes(fields.Where(field => field.Number == LineAttributesField).Select(field => field.Bytes)),
                appAttributes
            );
        }

        // Each attribute's key and its value written as text, whichever kind of value it holds.
        private static Dictionary<string, string> ReadAttributes(IEnumerable<ReadOnlyMemory<byte>> keyValues)
        {
            var attributes = new Dictionary<string, string>();

            foreach (var keyValue in keyValues)
            {
                var fields = ReadFields(keyValue);

                var key = Text(fields.First(field => field.Number == KeyValueKeyField));

                var value = fields
                    .Where(field => field.Number == KeyValueValueField)
                    .Select(field => ReadFields(field.Bytes).FirstOrDefault())
                    .FirstOrDefault();

                attributes[key] = value.Number switch
                {
                    AnyValueStringField => Text(value),
                    AnyValueBoolField => value.Varint != 0 ? "true" : "false",
                    AnyValueIntField => ((long)value.Varint).ToString(CultureInfo.InvariantCulture),
                    AnyValueDoubleField => BitConverter.ToDouble(value.Bytes.Span).ToString(CultureInfo.InvariantCulture),
                    _ => string.Empty,
                };
            }

            return attributes;
        }

        private static IEnumerable<ReadOnlyMemory<byte>> Fields(ReadOnlyMemory<byte> message, int number)
        {
            return ReadFields(message).Where(field => field.Number == number).Select(field => field.Bytes);
        }

        private static string Text(ProtobufField field)
        {
            return OnlyValidUtf8.GetString(field.Bytes.Span);
        }

        // The fields of one protobuf message, in the order they were written.
        private static List<ProtobufField> ReadFields(ReadOnlyMemory<byte> message)
        {
            var fields = new List<ProtobufField>();

            var position = 0;

            while (position < message.Length)
            {
                var key = ReadVarint(message.Span, ref position);

                var number = (int)(key >> 3);

                switch (key & 7)
                {
                    case VarintWireType:
                        fields.Add(new ProtobufField(number, ReadOnlyMemory<byte>.Empty, ReadVarint(message.Span, ref position)));
                        break;
                    case Fixed64WireType:
                        fields.Add(new ProtobufField(number, message.Slice(position, 8), 0));
                        position += 8;
                        break;
                    case LengthDelimitedWireType:
                        var length = (int)ReadVarint(message.Span, ref position);
                        fields.Add(new ProtobufField(number, message.Slice(position, length), 0));
                        position += length;
                        break;
                    case Fixed32WireType:
                        fields.Add(new ProtobufField(number, message.Slice(position, 4), 0));
                        position += 4;
                        break;
                    default:
                        throw new InvalidDataException($"Field {number} has wire type {key & 7}, which OTLP does not use.");
                }
            }

            return fields;
        }

        private static ulong ReadVarint(ReadOnlySpan<byte> bytes, ref int position)
        {
            ulong value = 0;

            for (var shift = 0; ; shift += 7)
            {
                var part = bytes[position++];

                value |= (ulong)(part & 0x7F) << shift;

                if ((part & 0x80) == 0)
                {
                    return value;
                }
            }
        }

        // One field of a protobuf message: its number, and its bytes or its whole-number value.
        private readonly record struct ProtobufField(int Number, ReadOnlyMemory<byte> Bytes, ulong Varint);
    }
}
