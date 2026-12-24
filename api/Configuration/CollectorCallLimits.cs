using System;
using System.Text;
using System.Text.Unicode;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// How much the app sends to its shard's node collector in one call. The collector takes at
    /// most 4 MB in a call and refuses a larger one whole, so every line in it would be lost. A
    /// burst of errors with long stacks, sent in calls of 512 as the library does by itself, would
    /// be lost just when it matters (measured on 25 Dec 2026). So a call holds few records, and a
    /// long value is cut. The log lines (<see cref="NodeCollectorLogSink"/>) and the spans
    /// (<see cref="LongValueCuttingSpanProcessor"/>) keep to the same limits, which are the same
    /// in every API template.
    /// </summary>
    public static class CollectorCallLimits
    {
        /// <summary>
        /// The most log lines, or spans, in one call.
        /// </summary>
        public const int MostRecordsInOneCall = 50;

        /// <summary>
        /// The longest text of a line, and the longest stack of an exception, in bytes as sent.
        /// </summary>
        public const int LongestTextInBytes = 32_768;

        /// <summary>
        /// The longest any other value may be, in bytes as sent.
        /// </summary>
        public const int LongestValueInBytes = 4_096;

        /// <summary>
        /// What a cut value ends in, inside its limit.
        /// </summary>
        public const string CutMark = "[cut]";

        /// <summary>
        /// The value of an attribute, cut at the limit its name sets when it is a text. A number,
        /// a yes or no and an absent value have nothing to cut.
        /// </summary>
        public static object CutAttribute(string name, object value)
        {
            if (value is not string text)
            {
                return value;
            }

            return Cut(text, name == ExceptionAttributes.StackTrace ? LongestTextInBytes : LongestValueInBytes);
        }

        /// <summary>
        /// The text as it is when it is within the limit, otherwise its start and the cut mark,
        /// together no longer than the limit. The bytes are those of UTF-8, which the text is sent
        /// in, and a character is kept whole or left out.
        /// </summary>
        public static string Cut(string text, int longestInBytes)
        {
            if (Encoding.UTF8.GetByteCount(text) <= longestInBytes)
            {
                return text;
            }

            // Fills what the limit leaves beside the mark, and says how much of the text went in.
            Utf8.FromUtf16(text, new byte[longestInBytes - CutMark.Length], out var charactersKept, out _);

            return string.Concat(text.AsSpan(0, charactersKept), CutMark);
        }
    }
}
