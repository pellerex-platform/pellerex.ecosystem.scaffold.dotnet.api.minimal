using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in route that calls another service and the app's database, and writes log lines,
    /// added only to the apps <see cref="NodeCollectorTraceTests"/> and
    /// <see cref="NodeCollectorLineTests"/> start, so the spans of the calls an app makes while it
    /// answers a request, and its lines, can be read. It answers at two addresses, one of them with
    /// an id in it. Both calls go to addresses with a query or a query text,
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
        /// The route's other address, with an id in it.
        /// </summary>
        public const string RouteWithAnId = "v1/orders/42";

        /// <summary>
        /// The text of the line the route writes when it is called, at information level.
        /// </summary>
        public const string LineText = "Reading order 42.";

        /// <summary>
        /// The text of the line the route writes with the exception of the service call that
        /// failed, at error level.
        /// </summary>
        public const string ErrorLineText = "The service of order 42 did not answer.";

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

        private const int DefaultOrderId = 42;

        private readonly IHttpClientFactory httpClientFactory;
        private readonly ILogger<OutgoingCallsRouteMock> logger;

        public OutgoingCallsRouteMock(IHttpClientFactory httpClientFactory, ILogger<OutgoingCallsRouteMock> logger)
        {
            this.httpClientFactory = httpClientFactory;
            this.logger = logger;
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
        [HttpGet("orders/{id:int}")]
        [MapToApiVersion("1.0")]
        public async Task<IActionResult> Call(int id = DefaultOrderId)
        {
            this.logger.LogDebug("Order {OrderId} is about to be read.", id);

            this.logger.LogInformation("Reading order {OrderId}.", id);

            using var client = this.httpClientFactory.CreateClient();

            try
            {
                await CallAServiceAsync(client);
            }
            catch (HttpRequestException error)
            {
                this.logger.LogError(error, "The service of order {OrderId} did not answer.", id);
            }

            await CallADatabaseAsync();

            return Ok();
        }

        /// <summary>
        /// Calls the service, where nothing listens: the call fails at once, and is recorded all
        /// the same.
        /// </summary>
        public static async Task CallAServiceAsync(HttpClient client)
        {
            using var reply = await client.GetAsync(CalledAddressWithQueryText);
        }

        /// <summary>
        /// Sends the query to the database, on a connection that was never opened: the command
        /// fails at once, and is recorded all the same.
        /// </summary>
        public static async Task CallADatabaseAsync()
        {
            try
            {
                await using var connection = new SqlConnection(ConnectionString);

                await using var command = new SqlCommand(DatabaseQueryText, connection);

                await command.ExecuteScalarAsync();
            }
            catch (InvalidOperationException)
            {
                // As it should: the connection was never opened.
            }
        }
    }
}
