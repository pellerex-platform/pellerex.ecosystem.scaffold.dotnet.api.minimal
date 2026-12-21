using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace RepoUniquePascalIdentifier.Health
{
    /// <summary>
    /// The address of the database check (<see cref="IDatabaseCheckService"/>), beside the three
    /// health addresses of the shared library (CommonLibrary's MapHealthTestAddresses).
    /// </summary>
    public static class DatabaseCheckExtensions
    {
        /// <summary>
        /// The database check's address, under the prefix of /health/startup, /health/live and
        /// /health/ready (decided 22 Dec 2026, plan step 1420, the same in every API template).
        /// </summary>
        private const string Address = "/health/database";

        /// <summary>
        /// Maps GET <see cref="Address"/>, which asks the database once and answers in one word:
        /// 200 with {"database": "reached"}, 503 with {"database": "not-reached"}, or 200 with
        /// {"database": "none"} for an app with no connection string. The answer never holds an
        /// error, a server or database name or the connection string. The app checks no caller:
        /// only Pellerex's own switch job is meant to ask it, and keeping every other caller out
        /// is the job of Pellerex's front door, not the app's.
        /// </summary>
        public static IEndpointRouteBuilder MapDatabaseCheckAddress(
            this IEndpointRouteBuilder endpoints
        )
        {
            endpoints.MapGet(
                Address,
                async (IDatabaseCheckService databaseCheck) =>
                {
                    var databaseAnswer = await databaseCheck.CheckDatabaseAsync();

                    var statusCode =
                        databaseAnswer == DatabaseCheckResponseViewModel.NotReached
                            ? StatusCodes.Status503ServiceUnavailable
                            : StatusCodes.Status200OK;

                    return Results.Json(
                        new DatabaseCheckResponseViewModel { Database = databaseAnswer },
                        statusCode: statusCode
                    );
                }
            );

            return endpoints;
        }
    }
}
