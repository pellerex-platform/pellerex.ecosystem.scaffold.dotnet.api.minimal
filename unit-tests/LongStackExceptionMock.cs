using System;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// An exception with a stack of 40,000 characters, longer than the node collector is sent, as
    /// one from deep inside a library can have.
    /// </summary>
    public sealed class LongStackExceptionMock : Exception
    {
        private const int StackLength = 40_000;

        private static readonly string LongStack = new('s', StackLength);

        public LongStackExceptionMock(string message)
            : base(message)
        {
        }

        public override string StackTrace => LongStack;
    }
}
