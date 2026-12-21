using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.Extensions.Logging;

namespace RepoUniquePascalIdentifier.Health
{
    /// <inheritdoc cref="IDatabaseCheckService"/>
    public class DatabaseCheckService : IDatabaseCheckService
    {
        /// <summary>
        /// The longest the check waits for the database, to open its connection and answer the
        /// query together (decided 22 Dec 2026, plan step 1420). The connection string's own time
        /// limit, 30 seconds in the one Pellerex writes for an app, is longer, so the check ends
        /// the wait itself.
        /// </summary>
        private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

        // The one query the check makes: it reads no table of the app's and saves nothing.
        private const string ReadOnlyQuery = "SELECT 1";

        // The connection string's word for taking a connection from the pool of connections the
        // app keeps open.
        private const string PoolingKeyword = "Pooling";

        private readonly AppSecrets appSecrets;
        private readonly DbProviderFactory databaseDriver;
        private readonly ILogger<DatabaseCheckService> logger;

        /// <summary>
        /// The check, with the app's secrets, the driver of the app's database (Startup) and the
        /// app's logger.
        /// </summary>
        public DatabaseCheckService(
            AppSecrets appSecrets,
            DbProviderFactory databaseDriver,
            ILogger<DatabaseCheckService> logger
        )
        {
            this.appSecrets = appSecrets;
            this.databaseDriver = databaseDriver;
            this.logger = logger;
        }

        /// <inheritdoc />
        public async Task<string> CheckDatabaseAsync()
        {
            if (this.appSecrets.DbConnectionString.IsEmpty())
            {
                return DatabaseCheckResponseViewModel.None;
            }

            using var timeLimit = new CancellationTokenSource(TimeLimit);

            try
            {
                await this.RunTheReadOnlyQueryAsync(timeLimit.Token);
            }
            catch (Exception exception)
                when (exception is DbException or OperationCanceledException or ArgumentException)
            {
                // The driver's own failures: the database refused or could not be found
                // (DbException), the time limit ended the wait (OperationCanceledException) or the
                // connection string could not be read (ArgumentException). Their texts name no
                // password and no connection string.
                if (timeLimit.IsCancellationRequested)
                {
                    this.logger.LogWarning(
                        "Database check: the database did not answer within {TimeLimitSeconds} seconds",
                        TimeLimit.TotalSeconds
                    );

                    return DatabaseCheckResponseViewModel.NotReached;
                }

                this.logger.LogWarning(exception, "Database check: the database was not reached");

                return DatabaseCheckResponseViewModel.NotReached;
            }

            return DatabaseCheckResponseViewModel.Reached;
        }

        // Opens a new connection to the database the app's connection string names, never one
        // from the app's pool, so a refusal that came after the app's last call (a changed
        // password, a closed firewall) is found, and runs the query on it.
        private async Task RunTheReadOnlyQueryAsync(CancellationToken timeLimit)
        {
            var connectionString = this.databaseDriver.CreateConnectionStringBuilder();
            connectionString.ConnectionString = this.appSecrets.DbConnectionString;
            connectionString[PoolingKeyword] = false;

            await using var connection = this.databaseDriver.CreateConnection();
            connection.ConnectionString = connectionString.ConnectionString;

            await connection.OpenAsync(timeLimit);

            await using var command = connection.CreateCommand();
            command.CommandText = ReadOnlyQuery;

            await command.ExecuteScalarAsync(timeLimit);
        }
    }
}
