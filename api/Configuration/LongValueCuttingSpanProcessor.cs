using CommonLibrary.Extensions;
using OpenTelemetry;
using System;
using System.Diagnostics;
using System.Linq;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Cuts the long values of each span the app sends to its shard's node collector, so a call to
    /// it stays under the size it takes (<see cref="CollectorCallLimits"/>).
    /// <code>
    ///   an exception is recorded on a span: by HttpClient when a call fails, or by the app's code
    ///        |
    ///   this processor's listener gives .NET the values to record, already cut
    ///        |
    ///   the span ends, and this processor cuts its name, its error text and its attributes
    ///        |
    ///   the exporter's own processor, added after this one, takes the span
    /// </code>
    /// An exception is cut as it is recorded because .NET lets nobody change what a span holds of
    /// it afterwards. For the same reason, an event the app's own code writes by hand
    /// (Activity.AddEvent) is sent as it was written. Added once, in Startup.Traces, only when the
    /// shard names a node collector. Counterpart: <see cref="NodeCollectorLogSink"/>, which cuts
    /// the log lines.
    /// </summary>
    public sealed class LongValueCuttingSpanProcessor : BaseProcessor<Activity>
    {
        private readonly ActivityListener exceptionListener;

        /// <summary>
        /// Starts to listen for the exceptions recorded on the app's spans.
        /// </summary>
        public LongValueCuttingSpanProcessor()
        {
            // It names no sampler, so it has no say in which spans are recorded.
            this.exceptionListener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                ExceptionRecorder = CutException,
            };

            ActivitySource.AddActivityListener(this.exceptionListener);
        }

        /// <summary>
        /// Cuts what is too long on a span that has ended.
        /// </summary>
        public override void OnEnd(Activity span)
        {
            span.DisplayName = CollectorCallLimits.Cut(span.DisplayName, CollectorCallLimits.LongestValueInBytes);

            if (span.StatusDescription.IsFull())
            {
                span.SetStatus(
                    span.Status,
                    CollectorCallLimits.Cut(span.StatusDescription, CollectorCallLimits.LongestValueInBytes)
                );
            }

            // A list of its own: writing an attribute changes the list that is read.
            foreach (var attribute in span.TagObjects.ToArray())
            {
                var value = CollectorCallLimits.CutAttribute(attribute.Key, attribute.Value);

                if (!ReferenceEquals(value, attribute.Value))
                {
                    span.SetTag(attribute.Key, value);
                }
            }
        }

        /// <summary>
        /// Stops listening when the app stops.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                this.exceptionListener.Dispose();
            }

            base.Dispose(disposing);
        }

        // .NET adds an exception's type, message and stack to a span itself, each only when it is
        // not already among the values. So the two that can be long are put there first, and every
        // value is then cut.
        private static void CutException(Activity span, Exception exception, ref TagList values)
        {
            AddWhenMissing(ref values, ExceptionAttributes.Message, exception.Message);
            AddWhenMissing(ref values, ExceptionAttributes.StackTrace, exception.ToString());

            for (var place = 0; place < values.Count; place++)
            {
                var value = values[place];

                values[place] = new(value.Key, CollectorCallLimits.CutAttribute(value.Key, value.Value));
            }
        }

        private static void AddWhenMissing(ref TagList values, string name, string value)
        {
            foreach (var present in values)
            {
                if (present.Key == name)
                {
                    return;
                }
            }

            values.Add(name, value);
        }
    }
}
