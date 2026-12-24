using System.Collections.Generic;
using System.Diagnostics;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A span the stand-in node collector was sent (<see cref="NodeCollectorMock"/>): its trace,
    /// name and kind, its own attributes, those of each event on it, such as an exception, the text
    /// of its error, and the attributes of the app that sent it, such as its service name.
    /// </summary>
    public sealed record ReceivedSpan(
        string TraceId,
        string Name,
        ActivityKind Kind,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyList<IReadOnlyDictionary<string, string>> Events,
        string ErrorText,
        IReadOnlyDictionary<string, string> AppAttributes
    );
}
