using CommonLibrary.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// Stand-in routes that take an order, added only to the apps <see cref="JsonBodyTests"/>
    /// starts, so what the app reads from a request body and writes in a reply can be seen: one
    /// answers with the order it was sent, the other with how many orders were nested in it. The
    /// template has no route that takes a request body. The ApiController attribute makes it a
    /// controller without the Controller ending a real one has.
    /// </summary>
    [ApiController]
    [ApiVersion("1.0")]
    public class OrderRouteMock : ControllerBase
    {
        public const string PlaceRoute = "v1/orders";
        public const string CountRoute = "v1/orders/count";

        /// <summary>
        /// The app the given factory starts, with these routes added to it.
        /// </summary>
        public static WebApplicationFactory<Program> AddTo(WebApplicationFactory<Program> factory)
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddControllers().AddApplicationPart(typeof(OrderRouteMock).Assembly)
                )
            );
        }

        [HttpPost("orders")]
        [MapToApiVersion("1.0")]
        public ActionResult<OrderMock> Place([FromBody] OrderMock order)
        {
            return Ok(order);
        }

        [HttpPost("orders/count")]
        [MapToApiVersion("1.0")]
        public ActionResult<int> Count([FromBody] OrderMock order)
        {
            var count = 0;

            for (var current = order; current.IsFull(); current = current.PartOf)
            {
                count++;
            }

            return Ok(count);
        }
    }
}
