using CommonLibrary.Extensions;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using Serilog.Sinks.ApplicationInsights.Formatters;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Sends each line the app's logger writes to its shard's node collector, when the shard names
    /// one. On AWS the collector keeps the lines in the app's own log store, where Pellerex's Logs
    /// page reads them as it reads an app's lines on Azure: the same text, and the same names.
    /// <code>
    ///   the app writes a line, and Serilog hands it to its console, its files and this sink
    ///        |
    ///   the sink makes the record: the line's text and values, its exception, the name of its
    ///   request, each cut when it is too long
    ///        |
    ///   the OpenTelemetry logger adds the trace id and span id, and holds the record
    ///        |
    ///   its exporter sends the records in batches, on a thread of its own, over gRPC
    /// </code>
    /// Serilog stays the app's one logger. The OpenTelemetry logger behind this sink is the sink's
    /// own, and takes lines from nowhere else, so no line is sent twice and nothing the exporter
    /// says about itself comes back as a line. When the collector does not answer, the exporter
    /// holds up to 2,048 lines and drops the rest, and the code that logs never waits. Built once,
    /// in <see cref="LoggingConfigurations"/>. The platform's own services send their lines the
    /// same way. Counterpart: Startup.Traces, which sends the traces.
    /// </summary>
    public sealed class NodeCollectorLogSink : ILogEventSink, IDisposable
    {
        // The name the line's template has on Azure, where the Application Insights sink adds it.
        private const string MessageTemplateAttribute = "MessageTemplate";

        // A line's text as the Application Insights sink writes it: its texts without quotes, and
        // its lists and objects as JSON.
        private static readonly MessageTemplateTextFormatter LineText = new("{Message:lj}");

        // Writes a line's values as they are written on Azure: it is the Application Insights
        // sink's own.
        private static readonly ApplicationInsightsJsonValueFormatter ValueText = new();

        private readonly ILoggerFactory loggerFactory;
        private readonly ILogger logger;

        /// <summary>
        /// Starts the export of log lines to the given node collector.
        /// </summary>
        public NodeCollectorLogSink(Uri nodeCollector)
        {
            this.loggerFactory = LoggerFactory.Create(logging =>
            {
                // The lowest level a line is written at is Serilog's to say, so none is left out here.
                logging.SetMinimumLevel(LogLevel.Trace);

                logging.AddOpenTelemetry(openTelemetry =>
                {
                    openTelemetry.IncludeFormattedMessage = true;
                    openTelemetry.SetResourceBuilder(Startup.NameTheApp(ResourceBuilder.CreateDefault()));
                    openTelemetry.AddOtlpExporter((exporter, sending) =>
                    {
                        Startup.PointAtTheNodeCollector(exporter, nodeCollector);
                        sending.BatchExportProcessorOptions.MaxExportBatchSize = CollectorCallLimits.MostRecordsInOneCall;
                    });
                });
            });

            this.logger = this.loggerFactory.CreateLogger(CloudRoleNameTelemetryInitializer.ServiceName);
        }

        /// <summary>
        /// Hands one line to the exporter, on the thread that writes it, so it carries the trace id
        /// and span id of the work it was written for.
        /// </summary>
        public void Emit(LogEvent logEvent)
        {
            var text = CollectorCallLimits.Cut(RenderText(logEvent), CollectorCallLimits.LongestTextInBytes);

            this.logger.Log(ReadLevel(logEvent.Level), default, BuildAttributes(logEvent), null, (_, _) => text);
        }

        /// <summary>
        /// Sends the lines still held, for at most five seconds, as long as the traces have, and
        /// ends the export.
        /// </summary>
        public void Dispose()
        {
            this.loggerFactory.Dispose();
        }

        private static string RenderText(LogEvent logEvent)
        {
            using var text = new StringWriter();

            LineText.Format(logEvent, text);

            return text.ToString();
        }

        // The values the line carries on Azure, under the same names, then its exception and the
        // name of the request it was written in.
        private static KeyValuePair<string, object>[] BuildAttributes(LogEvent logEvent)
        {
            var attributes = new Dictionary<string, object>();

            foreach (var property in logEvent.Properties)
            {
                attributes[property.Key] = ReadValue(property.Key, property.Value);
            }

            attributes[MessageTemplateAttribute] = logEvent.MessageTemplate.Text;

            if (logEvent.Exception.IsFull())
            {
                attributes[ExceptionAttributes.Type] = logEvent.Exception.GetType().FullName;
                attributes[ExceptionAttributes.Message] = logEvent.Exception.Message;
                attributes[ExceptionAttributes.StackTrace] = logEvent.Exception.ToString();
            }

            var requestOperation = RequestOperationName.Find(Activity.Current);

            if (requestOperation.IsFull())
            {
                attributes[RequestOperationName.Attribute] = requestOperation;
            }

            return attributes
                .Select(attribute => KeyValuePair.Create(
                    attribute.Key,
                    CollectorCallLimits.CutAttribute(attribute.Key, attribute.Value)
                ))
                .ToArray();
        }

        // A number and a yes or no go as they are. Everything else goes as the text it is on Azure.
        private static object ReadValue(string name, LogEventPropertyValue value)
        {
            if (value is ScalarValue { Value: bool or int or long or double } scalar)
            {
                return scalar.Value;
            }

            var written = new Dictionary<string, string>();

            ValueText.Format(name, value, written);

            return written[name];
        }

        private static LogLevel ReadLevel(LogEventLevel level)
        {
            return level switch
            {
                LogEventLevel.Verbose => LogLevel.Trace,
                LogEventLevel.Debug => LogLevel.Debug,
                LogEventLevel.Information => LogLevel.Information,
                LogEventLevel.Warning => LogLevel.Warning,
                LogEventLevel.Error => LogLevel.Error,
                _ => LogLevel.Critical,
            };
        }
    }
}
