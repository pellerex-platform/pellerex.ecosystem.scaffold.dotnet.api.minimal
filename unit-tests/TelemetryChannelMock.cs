using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.Channel;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in for the channel that sends the app's records to Application Insights, given to the
    /// apps <see cref="QueryTextRemovingTelemetryInitializerTests"/> starts, and to the log store's
    /// telemetry configuration in <see cref="CloudRoleNameTelemetryInitializerTests"/>. The telemetry
    /// library hands it each record once every telemetry initializer has run, as it hands the real
    /// channel; it keeps the records for the test to read and sends nothing. When the library has it
    /// send everything it holds, as the app does when it stops, it notes which records that covers
    /// (<see cref="TelemetryFlushOnStopHostedServiceTests"/>).
    /// </summary>
    public class TelemetryChannelMock : ITelemetryChannel, IAsyncFlushable
    {
        // The library makes a request record once the reply has gone, so a test may read the reply
        // before the record arrives. It waits for the record this long at most.
        private static readonly TimeSpan LongestWaitForARecord = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PauseBetweenLooks = TimeSpan.FromMilliseconds(50);

        private readonly ConcurrentQueue<ITelemetry> recordsSent = new();

        public bool? DeveloperMode { get; set; }

        public string EndpointAddress { get; set; }

        /// <summary>
        /// The records the library had handed over when it last had the channel send everything it
        /// holds; empty until it does.
        /// </summary>
        public ITelemetry[] RecordsHeldAtTheLastFlush { get; private set; } = [];

        /// <summary>
        /// The token the library gave the last flush, which ends the wait for it.
        /// </summary>
        public CancellationToken TokenOfTheLastFlush { get; private set; }

        /// <summary>
        /// True for a monitor that takes the records and never answers: a flush then never ends by
        /// itself, only when its token is cancelled, as the real channel's does.
        /// </summary>
        public bool MonitorNeverAnswers { get; init; }

        /// <summary>
        /// Keeps the record the library hands over, in place of sending it.
        /// </summary>
        public void Send(ITelemetry item)
        {
            this.recordsSent.Enqueue(item);
        }

        public void Flush() { }

        /// <summary>
        /// Notes the records the real channel would send now and the token that ends the wait, in
        /// place of sending them, and answers that they were sent, or, for a monitor that never
        /// answers, waits until the token is cancelled.
        /// </summary>
        public Task<bool> FlushAsync(CancellationToken cancellationToken)
        {
            this.RecordsHeldAtTheLastFlush = this.recordsSent.ToArray();
            this.TokenOfTheLastFlush = cancellationToken;

            return this.MonitorNeverAnswers ? WaitUntilCancelledAsync(cancellationToken) : Task.FromResult(true);
        }

        public void Dispose() { }

        // Ends cancelled when the token is cancelled, as the real channel's flush does then.
        private static async Task<bool> WaitUntilCancelledAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);

            return true;
        }

        /// <summary>
        /// The first record of the given kind that <paramref name="isTheRecord"/> picks, looked for
        /// until it arrives or ten seconds have passed; null when none arrives.
        /// </summary>
        public async Task<TRecord> WaitForRecordAsync<TRecord>(Func<TRecord, bool> isTheRecord)
            where TRecord : class, ITelemetry
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForARecord;

            while (true)
            {
                var record = this.recordsSent.OfType<TRecord>().FirstOrDefault(isTheRecord);

                if (record.IsFull() || DateTime.UtcNow >= waitEndsAt)
                {
                    return record;
                }

                await Task.Delay(PauseBetweenLooks);
            }
        }
    }
}
