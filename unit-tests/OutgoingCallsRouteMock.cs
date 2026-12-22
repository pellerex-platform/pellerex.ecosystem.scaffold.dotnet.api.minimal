using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in route that calls another service and the app's database, added only to the apps
    /// <see cref="NodeCollectorTraceTests"/> starts, so the spans of the calls an app makes while
    /// it answers a request can be read. Both calls go to addresses with a query or a query text,
    /// and both fail at once without leaving the computer: nothing listens on the port the service
    /// call goes to, and the database command is run on a connection that was never opened. The
    /// recorders record each call all the same. The template has no route that calls out. The
    /// ApiController attribute makes it a controller without the Controller ending a real one has.
    /// </summary>
    [ApiController]
    [ApiVersion("1.0")]
    public class OutgoingCallsRouteMock : ControllerBase
    {
        public const string Route = "v1/calls";

        /// <summary>
        /// The address of the service the route calls, with a query.
        /// </summary>
        public const string CalledAddressWithQueryText = QueryTextRemovingTelemetryInitializerTests.CalledAddress + "?Key=Value";

        /// <summary>
        /// The query the route sends to the database, with the value it looks for written in.
        /// </summary>
        public const string DatabaseQueryText = "SELECT Name FROM Orders WHERE Id = 42";

        // A database on this computer, on a port nobody listens on; the connection is never opened.
        private const string ConnectionString = "Server=127.0.0.1,9;Database=Orders;Encrypt=False";

        private readonly IHttpClientFactory httpClientFactory;

        public OutgoingCallsRouteMock(IHttpClientFactory httpClientFactory)
        {
            this.httpClientFactory = httpClientFactory;
        }

        /// <summary>
        /// The app the given factory starts, with this route added to it.
        /// </summary>
        public static WebApplicationFactory<Program> AddTo(WebApplicationFactory<Program> factory)
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddControllers().AddApplicationPart(typeof(OutgoingCallsRouteMock).Assembly)
                )
            );
        }

        [HttpGet("calls")]
        [MapToApiVersion("1.0")]
        public async Task<IActionResult> Call()
        {
            try
            {
                using var client = this.httpClientFactory.CreateClient();

                using var reply = await client.GetAsync(CalledAddressWithQueryText);
            }
            catch (HttpRequestException)
            {
                // Nothing listens there: the call fails at once, and is recorded all the same.
            }

            try
            {
                await using var connection = new SqlConnection(ConnectionString);

                await using var command = new SqlCommand(DatabaseQueryText, connection);

                await command.ExecuteScalarAsync();
            }
            catch (InvalidOperationException)
            {
                // The connection was never opened: the command fails at once, and is recorded all
                // the same.
            }

            return Ok();
        }
    }
}
