using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// How the app reads a JSON request body and writes a JSON reply (Startup, AddJsonOptions):
    /// objects inside objects are read, a body nested past the limit is refused, names are in
    /// camelCase, a dictionary's keys too, a value that is null is left out, and one that is zero or
    /// false is sent.
    /// </summary>
    public class JsonBodyTests
    {
        // Written out on purpose: a change to the limit in Startup must fail a test.
        private const int DeepestBodyRead = 16;

        private const string NestedOrder = """
            {
              "reference": "A-1",
              "placedAt": "2026-12-17T07:30:00.5Z",
              "partOf": { "reference": "A-0", "partOf": { "reference": "A" } },
              "replacements": [ { "reference": "A-2" } ],
              "quantities": { "FloorLamp": 2 }
            }
            """;

        [Test]
        public async Task RequestBody_IsReadInFull_WhenItHoldsObjectsInsideObjects()
        {
            var (status, reply) = await SendOrderAsync(OrderRouteMock.PlaceRoute, NestedOrder);

            var order = JsonNode.Parse(reply);

            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That((string)order?["partOf"]?["partOf"]?["reference"]).IsEqualTo("A");
            await Assert.That((string)order?["replacements"]?[0]?["reference"]).IsEqualTo("A-2");
            await Assert.That((int?)order?["quantities"]?["floorLamp"]).IsEqualTo(2);
        }

        [Test]
        public async Task RequestBody_IsReadInFull_WhenItNestsAsDeepAsTheLimit()
        {
            var (status, reply) = await SendOrderAsync(
                OrderRouteMock.CountRoute,
                OrdersInsideOrders(DeepestBodyRead)
            );

            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(reply).IsEqualTo($"{DeepestBodyRead}");
        }

        [Test]
        public async Task RequestBody_IsRefused_WhenItNestsPastTheLimit()
        {
            var (status, _) = await SendOrderAsync(
                OrderRouteMock.CountRoute,
                OrdersInsideOrders(DeepestBodyRead + 1)
            );

            await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
        }

        [Test]
        public async Task Reply_LeavesOutNullAndSendsZeroAndFalseInCamelCase_WhenARouteAnswers()
        {
            var (_, reply) = await SendOrderAsync(OrderRouteMock.PlaceRoute, NestedOrder);

            var names = JsonNode.Parse(reply)?.AsObject().Select(member => member.Key);

            await Assert
                .That(string.Join(", ", names))
                .IsEqualTo("reference, giftWrapped, discountPercent, placedAt, partOf, replacements, quantities");
        }

        [Test]
        public async Task Reply_SendsADateInUtcAsItCame_WhenARouteAnswers()
        {
            var (_, reply) = await SendOrderAsync(OrderRouteMock.PlaceRoute, NestedOrder);

            await Assert.That((string)JsonNode.Parse(reply)?["placedAt"]).IsEqualTo("2026-12-17T07:30:00.5Z");
        }

        private static async Task<(HttpStatusCode status, string reply)> SendOrderAsync(
            string route,
            string order
        )
        {
            using var factory = new WebApplicationFactory<Program>();

            using var app = OrderRouteMock.AddTo(factory);

            using var client = app.CreateClient();

            using var body = new StringContent(order, Encoding.UTF8, MediaTypeNames.Application.Json);

            using var reply = await client.PostAsync(route, body);

            return (reply.StatusCode, await reply.Content.ReadAsStringAsync());
        }

        // An order inside an order, the given number of objects deep.
        private static string OrdersInsideOrders(int depth)
        {
            const string Opening = """{"partOf":""";

            return string.Concat(Enumerable.Repeat(Opening, depth - 1)) + "{}" + new string('}', depth - 1);
        }
    }
}
