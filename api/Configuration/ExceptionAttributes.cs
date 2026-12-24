namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// OpenTelemetry's own names for what is sent of an exception, on a log line and on a span.
    /// </summary>
    public static class ExceptionAttributes
    {
        /// <summary>The full name of its class.</summary>
        public const string Type = "exception.type";

        /// <summary>Its message.</summary>
        public const string Message = "exception.message";

        /// <summary>Its class, message and stack, with those of the exceptions inside it.</summary>
        public const string StackTrace = "exception.stacktrace";
    }
}
