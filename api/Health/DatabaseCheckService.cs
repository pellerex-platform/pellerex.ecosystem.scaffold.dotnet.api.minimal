using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using Microsoft.Data.SqlClient;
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

        // The parts a connection string names before the check signs in, in the driver's own words
        // for them (it reads Data Source for Server and Database for Initial Catalog too). Without
        // its database the driver would sign in to the login's default database instead, and
        // without the others it could not sign in at all (plan step 1420).
        private static readonly string[] PartsTheCheckSignsInWith =
        [
            "Server",
            "Initial Catalog",
            "User ID",
            "Password",
        ];

        // The one query the check makes: it reads no table of the app's and saves nothing.
        private const string ReadOnlyQuery = "SELECT 1";

        // The connection string's word for taking a connection from the pool of connections the
        // app keeps open.
        private const string PoolingKeyword = "Pooling";

        // The connection string's word for how many times the driver tries again to open a
        // connection after a refusal it counts as passing.
        private const string ConnectRetryCountKeyword = "ConnectRetryCount";

        // Why the database was not reached when the driver could not read the connection string.
        private const string UnreadableConnectionStringReason =
            "the connection string could not be read";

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
                var connectionString = this.databaseDriver.CreateConnectionStringBuilder();
                connectionString.ConnectionString = this.appSecrets.DbConnectionString;

                var partNotNamed = FindThePartNotNamed(connectionString);

                if (partNotNamed.IsFull())
                {
                    this.logger.LogWarning(
                        "Database check: the database was not reached (the connection string names no {PartNotNamed:l})",
                        partNotNamed
                    );

                    return DatabaseCheckResponseViewModel.NotReached;
                }

                await this.RunTheReadOnlyQueryAsync(connectionString, timeLimit.Token);
            }
            catch (Exception exception)
                when (exception
                        is DbException
                            or OperationCanceledException
                            or TimeoutException
                            or ArgumentException
                )
            {
                // The driver's own failures: the database refused or could not be found
                // (DbException), the time limit ended the wait (OperationCanceledException), the
                // connection string's own shorter time limit ran out while the driver was still
                // busy opening other connections (TimeoutException: it opens only a few new ones
                // at a time, a single one when the app has one processor) or the connection
                // string could not be read (ArgumentException).
                if (timeLimit.IsCancellationRequested)
                {
                    this.logger.LogWarning(
                        "Database check: the database did not answer within {TimeLimitSeconds} seconds",
                        TimeLimit.TotalSeconds
                    );

                    return DatabaseCheckResponseViewModel.NotReached;
                }

                this.logger.LogWarning(
                    "Database check: the database was not reached ({FailureReason:l})",
                    WhyTheDatabaseWasNotReached(exception)
                );

                return DatabaseCheckResponseViewModel.NotReached;
            }

            return DatabaseCheckResponseViewModel.Reached;
        }

        // The first part of PartsTheCheckSignsInWith the connection string leaves out or leaves
        // empty, or empty when it names them all.
        private static string FindThePartNotNamed(DbConnectionStringBuilder connectionString)
        {
            return PartsTheCheckSignsInWith.FirstOrDefault(part =>
                    !connectionString.TryGetValue(part, out var value)
                    || Convert.ToString(value).IsEmpty()
                ) ?? string.Empty;
        }

        // Why the database was not reached, in words that name no server, database, user or
        // password: SQL Server's error number (18456 a refused sign-in, 40615 a refused address,
        // 4060 a database it cannot open), never its text, which can name all four.
        private static string WhyTheDatabaseWasNotReached(Exception exception)
        {
            return exception switch
            {
                SqlException sqlServerError => $"SQL error {sqlServerError.Number}",
                ArgumentException => UnreadableConnectionStringReason,
                _ => exception.GetType().Name,
            };
        }

        // Opens a new connection to the database the connection string names, never one from the
        // app's pool, so a refusal that came after the app's last call (a changed password, a
        // closed firewall) is found, and runs the query on it. It opens it once: after a refusal
        // the driver counts as passing (SQL error 4060, a database that does not exist, is one) it
        // waits 10 seconds by default before it tries again, longer than the check's time limit,
        // so a second try would only turn the database's own answer into a wait that runs out (on
        // a local SQL Server, 21 Dec 2026, the line said "did not answer within 5 seconds" with
        // the second try and "SQL error 4060" without it).
        private async Task RunTheReadOnlyQueryAsync(
            DbConnectionStringBuilder connectionString,
            CancellationToken timeLimit
        )
        {
            connectionString[PoolingKeyword] = false;
            connectionString[ConnectRetryCountKeyword] = 0;

            await using var connection = this.databaseDriver.CreateConnection();
            connection.ConnectionString = connectionString.ConnectionString;

            await connection.OpenAsync(timeLimit);

            await using var command = connection.CreateCommand();
            command.CommandText = ReadOnlyQuery;

            await command.ExecuteScalarAsync(timeLimit);
        }
    }
}
