using System;
using System.Data;
using System.Data.Common;
using CommonLibrary.Extensions;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A connection to the database of a <see cref="DatabaseDriverMock"/>: it opens unless the
    /// driver's database refuses it, and its commands are <see cref="DatabaseCommandMock"/>. The
    /// database check opens it, runs one command and closes it, so it has no transaction and
    /// changes no database.
    /// </summary>
    public class DatabaseConnectionMock : DbConnection
    {
        private readonly DatabaseDriverMock driver;

        private ConnectionState state = ConnectionState.Closed;

        /// <summary>
        /// A closed connection to the given driver's database.
        /// </summary>
        public DatabaseConnectionMock(DatabaseDriverMock driver)
        {
            this.driver = driver;
        }

        /// <inheritdoc />
        public override string ConnectionString { get; set; }

        /// <inheritdoc />
        public override string Database => string.Empty;

        /// <inheritdoc />
        public override string DataSource => string.Empty;

        /// <inheritdoc />
        public override string ServerVersion => string.Empty;

        /// <inheritdoc />
        public override ConnectionState State => this.state;

        /// <summary>
        /// Keeps the connection string with the driver, then throws the driver's refusal when it
        /// has one, or opens.
        /// </summary>
        public override void Open()
        {
            this.driver.KeepTheConnectionStringAsked(this.ConnectionString);

            if (this.driver.RefusalOfTheConnection.IsFull())
            {
                throw this.driver.RefusalOfTheConnection;
            }

            this.state = ConnectionState.Open;
        }

        /// <inheritdoc />
        public override void Close()
        {
            this.state = ConnectionState.Closed;
        }

        /// <summary>
        /// Not offered: the database check never changes database.
        /// </summary>
        public override void ChangeDatabase(string databaseName)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not offered: the database check saves nothing, so it starts no transaction.
        /// </summary>
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        protected override DbCommand CreateDbCommand()
        {
            return new DatabaseCommandMock(this.driver) { Connection = this };
        }
    }
}
