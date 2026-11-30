using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.Channel;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in for the channel that sends the app's records to Application Insights, given to the
    /// apps <see cref="QueryTextRemovingTelemetryInitializerTests"/> starts. The telemetry library
    /// hands it each record once every telemetry initializer has run, as it hands the real channel;
    /// it keeps the records for the test to read and sends nothing.
    /// </summary>
    public class TelemetryChannelMock : ITelemetryChannel
    {
        // The library makes a request record once the reply has gone, so a test may read the reply
        // before the record arrives. It waits for the record this long at most.
        private static readonly TimeSpan LongestWaitForARecord = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PauseBetweenLooks = TimeSpan.FromMilliseconds(50);

        private readonly ConcurrentQueue<ITelemetry> recordsSent = new();

        public bool? DeveloperMode { get; set; }

        public string EndpointAddress { get; set; }

        /// <summary>
        /// Keeps the record the library hands over, in place of sending it.
        /// </summary>
        public void Send(ITelemetry item)
        {
            this.recordsSent.Enqueue(item);
        }

        public void Flush() { }

        public void Dispose() { }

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
