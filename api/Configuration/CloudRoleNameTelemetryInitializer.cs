using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Names the app as the cloud role of every record it sends to Application Insights, so the
    /// monitor can tell which app sent a record: the app's requests, outgoing calls, log lines,
    /// exceptions, measurements and events, and its live view. The name is the repository's
    /// normalised name, as the Go and Java templates name their records (the starter template
    /// follow-ups, 18 Dec 2026).
    /// <code>
    ///   the app takes a call, calls another service, writes a log line or meets an error
    ///        |
    ///   the telemetry library makes the record
    ///        |
    ///   this telemetry initializer, which the library runs on every record before it is sent
    ///        |
    ///   the record is sent with the app's name as its cloud role
    /// </code>
    /// The library owns the word: the name of the app that sent a record is its cloud role name.
    /// The library has no setting of its own for it, and gives a record none outside Azure App
    /// Service, so it is set with a telemetry initializer, as Microsoft's page on the classic API
    /// sets it (Telemetry initializers, Add a cloud role name and cloud role instance). A record
    /// whose role is already named, by the app's own code or by the library, keeps that name.
    /// It holds no state and is added to each of the app's two telemetry configurations. In
    /// <see cref="Startup"/> it is a singleton of the app's own configuration, which the requests,
    /// outgoing calls, measurements, events and the exceptions the library records go through; the
    /// live view reads the name through it when it starts. Counterpart:
    /// <see cref="LoggingConfigurations"/>, which adds it to the logger's own configuration, for
    /// the log lines and the exceptions the logger sends.
    /// </summary>
    public class CloudRoleNameTelemetryInitializer : ITelemetryInitializer
    {
        /// <summary>
        /// The app's name: its repository's normalised name, filled in from the token when the app
        /// is made, as the Go template's serviceName and the Java template's role name are. The
        /// spans and log lines the app sends to its shard's node collector carry it as their
        /// service name (<see cref="Startup.NameTheApp"/>).
        /// </summary>
        public const string ServiceName = "RepoUniqueNormalisedIdentifier";

        /// <summary>
        /// Sets the cloud role name of a record that has none to the app's name. The library may
        /// run it more than once on one record; a second run changes nothing.
        /// </summary>
        public void Initialize(ITelemetry telemetry)
        {
            if (telemetry.Context.Cloud.RoleName.IsEmpty())
            {
                telemetry.Context.Cloud.RoleName = ServiceName;
            }
        }
    }
}