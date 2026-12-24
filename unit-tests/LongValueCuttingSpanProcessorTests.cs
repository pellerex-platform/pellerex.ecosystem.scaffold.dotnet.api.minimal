using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using OpenTelemetry;
using OpenTelemetry.Trace;
using RepoUniquePascalIdentifier.Configuration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// What <see cref="LongValueCuttingSpanProcessor"/> does to a span the app's own code records,
    /// read from the span itself once it has ended. How the spans reach the node collector is in
    /// <see cref="NodeCollectorTraceTests"/>.
    /// </summary>
    public class LongValueCuttingSpanProcessorTests
    {
        private static readonly string LongValue = new('v', 40_000);

        [Test]
        public async Task Span_HasItsNameItsErrorTextAndItsAttributesCut_WhenTheyAreTooLong()
        {
            var span = ASpanThatEnded(span =>
            {
                span.DisplayName = LongValue;
                span.SetStatus(ActivityStatusCode.Error, LongValue);
                span.SetTag("order.note", LongValue);
                span.SetTag("order.customer", "a short value");
                span.SetTag("order.lines", 2);
            });

            await Assert.That(Bytes(span.DisplayName)).IsEqualTo(4_096);
            await Assert.That(span.Status).IsEqualTo(ActivityStatusCode.Error);
            await Assert.That(Bytes(span.StatusDescription)).IsEqualTo(4_096);
            await Assert.That(Bytes(span.GetTagItem("order.note"))).IsEqualTo(4_096);
            await Assert.That(span.GetTagItem("order.customer")).IsEqualTo("a short value");
            await Assert.That(span.GetTagItem("order.lines")).IsEqualTo(2);
        }

        // The two ways a developer records an exception: .NET's own, and OpenTelemetry's older one.
        [Test]
        [Arguments(true)]
        [Arguments(false)]
        public async Task ExceptionOnASpan_HasItsStackAndMessageCutAndItsTypeWhole_HoweverItIsRecorded(bool withDotNetsOwnMethod)
        {
            var exception = new LongStackExceptionMock(LongValue);

            var span = ASpanThatEnded(span =>
            {
                if (withDotNetsOwnMethod)
                {
                    span.AddException(exception);
                }
                else
                {
#pragma warning disable CS0618 // The older method still records exceptions in code that uses it.
                    span.RecordException(exception);
#pragma warning restore CS0618
                }
            });

            var values = span.Events.Single().Tags.ToDictionary(value => value.Key, value => value.Value);

            await Assert.That(Bytes(values["exception.stacktrace"])).IsEqualTo(32_768);
            await Assert.That(Bytes(values["exception.message"])).IsEqualTo(4_096);
            await Assert.That(values["exception.type"]).IsEqualTo(typeof(LongStackExceptionMock).FullName);
        }

        [Test]
        public async Task ValuesTheCodeGivesWithAnException_AreKeptAndCut_WhenItGivesItsOwn()
        {
            var span = ASpanThatEnded(span =>
                span.AddException(
                    new InvalidOperationException("The exception's own message."),
                    new TagList { { "exception.message", "The code's message." }, { "order.note", LongValue } }
                )
            );

            var values = span.Events.Single().Tags.ToDictionary(value => value.Key, value => value.Value);

            await Assert.That(values["exception.message"]).IsEqualTo("The code's message.");
            await Assert.That(Bytes(values["order.note"])).IsEqualTo(4_096);
        }

        private static Activity ASpanThatEnded(Action<Activity> record)
        {
            using var source = new ActivitySource(nameof(LongValueCuttingSpanProcessorTests));

            using var tracing = Sdk.CreateTracerProviderBuilder()
                .AddSource(source.Name)
                .AddProcessor(new LongValueCuttingSpanProcessor())
                .Build();

            using var span = source.StartActivity("order");

            record(span);

            span.Stop();

            return span;
        }

        private static int Bytes(object value)
        {
            return Encoding.UTF8.GetByteCount((string)value);
        }
    }
}
