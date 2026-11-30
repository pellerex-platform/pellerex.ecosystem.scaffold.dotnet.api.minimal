using CommonLibrary.Extensions;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using System;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Takes the query text (the part of an address after the question mark) off the address of
    /// every request record and every outgoing web call record the app sends to Application
    /// Insights. A query can carry values the caller or the platform's gateway adds to a call, and
    /// no log holds a query string (the scaffold safe defaults, decided 29 Nov 2026, plan step 441;
    /// the owner chose this change on 30 Nov 2026).
    /// <code>
    ///   a request comes in, or the app calls another service
    ///        |
    ///   the telemetry library makes the record, its address with the query text
    ///        |
    ///   this telemetry initializer, which the library runs on every record before it is sent
    ///        |
    ///   the record is sent with its address up to the question mark
    /// </code>
    /// Every other record (exceptions, database calls) is left as it is. The library owns the word:
    /// a class it runs on every record is a telemetry initializer, and initializers run before any
    /// record is sampled, shown on the live view or sent. Registered once, as a singleton, in
    /// <see cref="Startup"/>: the library keeps one list of initializers for the app, and this class
    /// holds no state. Counterpart: the log lines, which reach the store through a telemetry
    /// configuration of their own (<see cref="LoggingConfigurations"/>) and name the request path
    /// only.
    /// </summary>
    public class QueryTextRemovingTelemetryInitializer : ITelemetryInitializer
    {
        /// <summary>
        /// Sets the address of a request record, or the data of an outgoing call record whose data
        /// is a web address, to what comes before its first question mark. A record whose address
        /// has no question mark, and a record of any other kind, is left as it was. The library may
        /// run it more than once on one record; a second run changes nothing.
        /// </summary>
        public void Initialize(ITelemetry telemetry)
        {
            if (telemetry is RequestTelemetry request && request.Url.IsFull())
            {
                var address = request.Url.OriginalString;

                var addressWithoutQueryText = WithoutQueryText(address);

                if (addressWithoutQueryText.Length != address.Length)
                {
                    request.Url = new Uri(
                        addressWithoutQueryText,
                        request.Url.IsAbsoluteUri ? UriKind.Absolute : UriKind.Relative
                    );
                }
            }
            // The library labels some web calls with the name of the Azure service they reach
            // (Azure blob, Azure table and others) instead of Http, and a database call record holds
            // its command text, which can hold a question mark. So a call record is a web call when
            // its data is a web address.
            else if (
                telemetry is DependencyTelemetry call
                && Uri.TryCreate(call.Data, UriKind.Absolute, out var calledAddress)
                && (calledAddress.Scheme == Uri.UriSchemeHttp || calledAddress.Scheme == Uri.UriSchemeHttps)
            )
            {
                call.Data = WithoutQueryText(call.Data);
            }
        }

        private static string WithoutQueryText(string address)
        {
            var questionMark = address.IndexOf('?');

            return questionMark < 0 ? address : address[..questionMark];
        }
    }
}
