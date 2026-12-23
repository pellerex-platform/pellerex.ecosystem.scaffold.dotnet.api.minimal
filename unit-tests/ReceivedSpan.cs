using System.Collections.Generic;
using System.Diagnostics;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A span the stand-in node collector was sent (<see cref="TraceCollectorMock"/>): its trace,
    /// name and kind, its own attributes, and the attributes of the app that sent it, such as its
    /// service name.
    /// </summary>
    public sealed record ReceivedSpan(
        string TraceId,
        string Name,
        ActivityKind Kind,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyDictionary<string, string> AppAttributes
    );
}
