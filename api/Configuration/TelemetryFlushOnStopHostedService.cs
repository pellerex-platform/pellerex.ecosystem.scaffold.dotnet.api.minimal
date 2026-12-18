using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Hosting;
using System.Threading;
using System.Threading.Tasks;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Sends the records the app's telemetry still holds when the app stops, so a pod's last
    /// requests, outgoing calls and measurements reach the monitor. The library sends what it holds
    /// about every 30 seconds, and drops the rest when the app exits without a flush.
    /// <code>
    ///   Kubernetes stops the pod: after the chart's 15 second wait (preStop), the host is told
    ///   to stop the app (SIGTERM)
    ///        |
    ///   the web server stops taking calls and finishes the ones under way
    ///        |
    ///   this hosted service has the library send what it holds, and waits until it is sent
    ///   or the host's stop time is over
    ///        |
    ///   Program closes the logger, which sends its own last lines
    /// </code>
    /// Microsoft's page on the classic API recommends flushing as part of the application's
    /// shutdown so no telemetry is lost, with FlushAsync, which needs no pause after it (Core API
    /// for custom events and metrics, Flushing data). Registered in <see cref="Program"/> before
    /// the web host, so it stops after it: the host stops its hosted services in the reverse order
    /// of their registration. It holds no state. Counterpart: Log.CloseAndFlush in
    /// <see cref="Program"/>, which sends what the logger's own telemetry configuration
    /// (<see cref="LoggingConfigurations"/>) holds.
    /// </summary>
    public class TelemetryFlushOnStopHostedService : IHostedService
    {
        private readonly TelemetryClient telemetryClient;

        public TelemetryFlushOnStopHostedService(TelemetryClient telemetryClient)
        {
            this.telemetryClient = telemetryClient;
        }

        /// <summary>
        /// Nothing to do when the app starts.
        /// </summary>
        public Task StartAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Has the library send the records it holds and the measurements it is adding up, and
        /// waits until they are sent. The host cancels the token when its stop time is over, which
        /// ends the wait: 30 seconds by default, 100 in the chart (DOTNET_SHUTDOWNTIMEOUTSECONDS).
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            Task flush = this.telemetryClient.FlushAsync(cancellationToken);

            // A monitor that takes the records and never answers keeps the flush going until the
            // stop time cuts it short. That ends the wait and the app goes on stopping: it is not a
            // failure of the stop, which Program would log as a failed start. The library catches
            // its own sending errors and answers them with false, so the flush ends with an answer
            // or cut short, and either ends the wait.
            await flush.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}