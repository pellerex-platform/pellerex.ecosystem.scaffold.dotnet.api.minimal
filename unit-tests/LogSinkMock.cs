using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Serilog.Core;
using Serilog.Events;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in for the places the app's log lines go (the console, the log files, the log
    /// store), given to the logger of the app <see cref="HealthRouteTests"/> starts. It keeps each
    /// line the logger hands it for the test to read and writes nothing.
    /// </summary>
    public class LogSinkMock : ILogEventSink
    {
        // The request log writes a call's line once the reply has gone, so a test may read the
        // reply before the line arrives. It waits for the line this long at most.
        private static readonly TimeSpan LongestWaitForALine = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PauseBetweenLooks = TimeSpan.FromMilliseconds(50);

        private readonly ConcurrentQueue<LogEvent> linesWritten = new();

        /// <summary>
        /// The lines kept so far, in the order the logger handed them over.
        /// </summary>
        public IReadOnlyCollection<LogEvent> LinesWritten => this.linesWritten;

        /// <summary>
        /// Keeps the line the logger hands over, in place of writing it.
        /// </summary>
        public void Emit(LogEvent logEvent)
        {
            this.linesWritten.Enqueue(logEvent);
        }

        /// <summary>
        /// The first line that <paramref name="isTheLine"/> picks, looked for until it arrives or
        /// ten seconds have passed; null when none arrives.
        /// </summary>
        public async Task<LogEvent> WaitForLineAsync(Func<LogEvent, bool> isTheLine)
        {
            var waitEndsAt = DateTime.UtcNow + LongestWaitForALine;

            while (true)
            {
                var line = this.linesWritten.FirstOrDefault(isTheLine);

                if (line.IsFull() || DateTime.UtcNow >= waitEndsAt)
                {
                    return line;
                }

                await Task.Delay(PauseBetweenLooks);
            }
        }
    }
}
