using System.Collections.Generic;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A log line the stand-in node collector was sent (<see cref="NodeCollectorMock"/>): its text,
    /// its level as OpenTelemetry numbers it (9 for information, 13 for a warning, 17 for an error),
    /// the trace and span it was written in, both empty outside one, its own attributes, and the
    /// attributes of the app that sent it, such as its service name.
    /// </summary>
    public sealed record ReceivedLine(
        string Text,
        int SeverityNumber,
        string TraceId,
        string SpanId,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyDictionary<string, string> AppAttributes
    );
}
