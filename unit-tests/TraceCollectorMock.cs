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
    /// <see cref="NodeCollectorTraceTests"/> starts. It takes what the app's exporter sends the way
    /// the node collector does, over OTLP gRPC: HTTP/2 without TLS, on a port of its own on this
    /// computer, the export call of OTLP's trace service only. It keeps each span it is sent, with
    /// the attributes of the app that sent it, for the test to read, and answers that the spans
    /// were taken. One that never answers holds each export call until it is disposed, as a
    /// collector that has stopped answering would.
    /// <code>
    ///   the app's exporter sends a batch of spans: one gRPC message, over HTTP/2
    ///        |
    ///   this stand-in reads the message's protobuf fields: the app's attributes, then each span
    ///        |
    ///   it keeps the spans and answers with an empty reply and gRPC status 0, or never answers
    /// </code>
    /// Its own server makes its activities under a name of its own, so the app's recorders, which
    /// listen to every ASP.NET Core server in the process, never record the export calls it takes.
    /// </summary>
    public sealed class TraceCollectorMock : IAsyncDisposable
    {
        /// <summary>
        /// The address of the export call of OTLP's trace service, as gRPC names it.
        /// </summary>
        public const string ExportAddress = "/opentelemetry.proto.collector.trace.v1.TraceService/Export";

        private const string GrpcContentType = "application/grpc";
        private const string GrpcStatusTrailer = "grpc-status";
        private const string GrpcStatusOk = "0";

        // A gRPC message is framed by one byte that says whether it is compressed and four that
        // give its length.
        private const int GrpcFrameHeaderLength = 5;

        // The name the stand-in's own server makes its activities under, which no recorder of the
        // app listens to.
        private const string OwnActivityName = "RepoUniquePascalIdentifier.UnitTests.TraceCollectorMock";

        // The fields of OTLP's messages the stand-in reads (opentelemetry/proto, trace and common).
        private const int RequestResourceSpansField = 1;
        private const int ResourceSpansResourceField = 1;
        private const int ResourceSpansScopeSpansField = 2;
        private const int ResourceAttributesField = 1;
        private const int ScopeSpansSpansField = 2;
        private const int SpanTraceIdField = 1;
        private const int SpanNameField = 5;
        private const int SpanKindField = 6;
        private const int SpanAttributesField = 9;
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

        private readonly ConcurrentQueue<ReceivedSpan> spansReceived = new();
        private readonly ConcurrentQueue<string> contentTypesReceived = new();
        private readonly CancellationTokenSource stopping = new();
        private readonly bool neverAnswers;
        private WebApplication server;
        private int exportsHeld;
        private bool disposed;

        private TraceCollectorMock(bool neverAnswers)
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
        /// The export calls a stand-in that never answers is holding now.
        /// </summary>
        public int ExportsHeld => Volatile.Read(ref this.exportsHeld);

        /// <summary>
        /// Starts a stand-in on a free port of this computer, one that answers each export call, or,
        /// with <paramref name="neverAnswers"/>, one that holds each until it is disposed.
        /// </summary>
        public static async Task<TraceCollectorMock> StartAsync(bool neverAnswers = false)
        {
            var collector = new TraceCollectorMock(neverAnswers);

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
        /// The first span <paramref name="isTheSpan"/> picks, looked for until it arrives or fifteen
        /// seconds have passed; null when none arrives.
        /// </summary>
        public async Task<ReceivedSpan> WaitForSpanAsync(Func<ReceivedSpan, bool> isTheSpan)
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForASpan;

            while (true)
            {
                var span = this.spansReceived.FirstOrDefault(isTheSpan);

                if (span.IsFull() || DateTime.UtcNow >= waitEndsAt)
                {
                    return span;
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

        // Keeps the spans of an export call and answers it, or holds it until the stand-in stops.
        private async Task TakeExportAsync(HttpContext context)
        {
            if (context.Request.Path != ExportAddress)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;

                return;
            }

            this.contentTypesReceived.Enqueue(context.Request.ContentType);

            using var body = new MemoryStream();

            await context.Request.Body.CopyToAsync(body, context.RequestAborted);

            foreach (var span in ReadSpans(body.ToArray()))
            {
                this.spansReceived.Enqueue(span);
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

        // The spans of each gRPC message in the body, with the attributes of the app that sent them.
        private static List<ReceivedSpan> ReadSpans(byte[] body)
        {
            var spans = new List<ReceivedSpan>();

            for (var frame = 0; frame + GrpcFrameHeaderLength <= body.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(frame + 1, 4));

                var message = body.AsMemory(frame + GrpcFrameHeaderLength, length);

                foreach (var resourceSpans in Fields(message, RequestResourceSpansField))
                {
                    var appAttributes = Fields(resourceSpans, ResourceSpansResourceField)
                        .Select(resource => ReadAttributes(Fields(resource, ResourceAttributesField)))
                        .FirstOrDefault() ?? new Dictionary<string, string>();

                    foreach (var scopeSpans in Fields(resourceSpans, ResourceSpansScopeSpansField))
                    {
                        foreach (var span in Fields(scopeSpans, ScopeSpansSpansField))
                        {
                            spans.Add(ReadSpan(span, appAttributes));
                        }
                    }
                }

                frame += GrpcFrameHeaderLength + length;
            }

            return spans;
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
                    AnyValueBoolField => (value.Varint != 0).ToString(),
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
            return Encoding.UTF8.GetString(field.Bytes.Span);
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
