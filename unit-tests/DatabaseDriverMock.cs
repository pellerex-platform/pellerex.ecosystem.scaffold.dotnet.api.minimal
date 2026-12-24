using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in for the SQL Server driver, given to the app <see cref="DatabaseCheckTests"/>
    /// starts in place of SqlClientFactory. Its database answers the query, unless the test gives it
    /// a refusal of the connection or a failure of the query, and it keeps what the app asked of it
    /// for the test to read. Its connections are <see cref="DatabaseConnectionMock"/>.
    /// </summary>
    public class DatabaseDriverMock : DbProviderFactory
    {
        private readonly ConcurrentQueue<string> connectionStringsAsked = new();
        private readonly ConcurrentQueue<string> queriesRun = new();

        /// <summary>
        /// A driver whose database refuses every connection with <paramref name="refusalOfTheConnection"/>,
        /// or, once connected, fails every query with <paramref name="failureOfTheQuery"/>, and
        /// answers the query when neither is given.
        /// </summary>
        public DatabaseDriverMock(
            Exception refusalOfTheConnection = null,
            DbException failureOfTheQuery = null
        )
        {
            this.RefusalOfTheConnection = refusalOfTheConnection;
            this.FailureOfTheQuery = failureOfTheQuery;
        }

        /// <summary>
        /// What a connection fails with, or null when it opens: the database's refusal, or a failure
        /// of the driver's own.
        /// </summary>
        public Exception RefusalOfTheConnection { get; }

        /// <summary>
        /// What the database answers a query with, or null when it answers it.
        /// </summary>
        public DbException FailureOfTheQuery { get; }

        /// <summary>
        /// The connection string of every connection the app tried to open, refused ones included,
        /// in the order it tried them.
        /// </summary>
        public IReadOnlyCollection<string> ConnectionStringsAsked => this.connectionStringsAsked;

        /// <summary>
        /// The text of every query the app ran on an open connection, failed ones included.
        /// </summary>
        public IReadOnlyCollection<string> QueriesRun => this.queriesRun;

        /// <summary>
        /// A connection to this driver's database.
        /// </summary>
        public override DbConnection CreateConnection()
        {
            return new DatabaseConnectionMock(this);
        }

        /// <summary>
        /// SQL Server's own reader of a connection string, so the check reads the string as it
        /// does with the real driver, other names of a setting included (Database for Initial
        /// Catalog).
        /// </summary>
        public override DbConnectionStringBuilder CreateConnectionStringBuilder()
        {
            return new SqlConnectionStringBuilder();
        }

        /// <summary>
        /// Keeps the connection string of a connection the app tries to open.
        /// </summary>
        public void KeepTheConnectionStringAsked(string connectionString)
        {
            this.connectionStringsAsked.Enqueue(connectionString);
        }

        /// <summary>
        /// Keeps the text of a query the app runs.
        /// </summary>
        public void KeepTheQueryRun(string query)
        {
            this.queriesRun.Enqueue(query);
        }
    }
}
