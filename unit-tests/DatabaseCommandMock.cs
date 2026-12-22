using System;
using System.Data;
using System.Data.Common;
using CommonLibrary.Extensions;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A query on a <see cref="DatabaseConnectionMock"/>: it keeps its text with the driver, then
    /// answers 1, as <c>SELECT 1</c> does, or throws the driver's failure of the query. The database
    /// check asks only for that one value, so the command takes no parameters and reads no rows.
    /// </summary>
    public class DatabaseCommandMock : DbCommand
    {
        // What SELECT 1 answers.
        private const int AnswerOfTheQuery = 1;

        private readonly DatabaseDriverMock driver;

        /// <summary>
        /// A command on the given driver's database.
        /// </summary>
        public DatabaseCommandMock(DatabaseDriverMock driver)
        {
            this.driver = driver;
        }

        /// <inheritdoc />
        public override string CommandText { get; set; }

        /// <inheritdoc />
        public override int CommandTimeout { get; set; }

        /// <inheritdoc />
        public override CommandType CommandType { get; set; }

        /// <inheritdoc />
        public override bool DesignTimeVisible { get; set; }

        /// <inheritdoc />
        public override UpdateRowSource UpdatedRowSource { get; set; }

        /// <inheritdoc />
        protected override DbConnection DbConnection { get; set; }

        /// <inheritdoc />
        protected override DbTransaction DbTransaction { get; set; }

        /// <summary>
        /// Not offered: the database check's query takes no parameters.
        /// </summary>
        protected override DbParameterCollection DbParameterCollection =>
            throw new NotSupportedException();

        /// <summary>
        /// Keeps the query's text with the driver, then throws the driver's failure of the query
        /// when it has one, or answers 1.
        /// </summary>
        public override object ExecuteScalar()
        {
            this.driver.KeepTheQueryRun(this.CommandText);

            if (this.driver.FailureOfTheQuery.IsFull())
            {
                throw this.driver.FailureOfTheQuery;
            }

            return AnswerOfTheQuery;
        }

        /// <summary>
        /// Nothing to stop: the query answers at once.
        /// </summary>
        public override void Cancel() { }

        /// <summary>
        /// Nothing to prepare: the query is sent as it is.
        /// </summary>
        public override void Prepare() { }

        /// <summary>
        /// Not offered: the database check asks for one value only.
        /// </summary>
        public override int ExecuteNonQuery()
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not offered: the database check's query takes no parameters.
        /// </summary>
        protected override DbParameter CreateDbParameter()
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not offered: the database check asks for one value only, and reads no rows.
        /// </summary>
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            throw new NotSupportedException();
        }
    }
}
