using System.Data.Common;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A failure a database gives a driver, as SQL Server's driver throws its SqlException, which
    /// the framework does not let a test make. A <see cref="DatabaseDriverMock"/> throws it with
    /// the text the test gives it.
    /// </summary>
    public class DatabaseRefusalMock : DbException
    {
        /// <summary>
        /// A failure with the given text.
        /// </summary>
        public DatabaseRefusalMock(string message)
            : base(message) { }
    }
}
