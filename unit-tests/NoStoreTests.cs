using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// Every reply tells browsers and proxies to keep no copy (Cache-Control: no-store), since a
    /// reply can carry the data of a signed-in tenant, organisation or person. That covers the
    /// app's own routes, the health routes and the reply the shared library's error handling writes
    /// when a route fails, and no reply says a copy may be kept.
    /// </summary>
    public class NoStoreTests
    {
        [Test]
        [Arguments("v1/hello")]
        [Arguments("health/startup")]
        [Arguments("health/live")]
        [Arguments("health/ready")]
        public async Task Reply_SaysNoStore_WhenARouteAnswers(string route)
        {
            using var factory = new WebApplicationFactory<Program>();

            using var client = factory.CreateClient();

            // The health routes answer Healthy once the health test has run for the first time,
            // a moment after the app starts.
            await HealthRouteTests.WaitForTheFirstHealthTestAsync(client);

            using var reply = await client.GetAsync(route);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(reply.Headers.CacheControl?.NoStore).IsTrue();
            await Assert.That(reply.Headers.CacheControl?.Public).IsFalse();
            await Assert.That(reply.Headers.CacheControl?.MaxAge).IsNull();
        }

        [Test]
        public async Task ErrorReply_SaysNoStore_WhenARouteFails()
        {
            using var factory = new WebApplicationFactory<Program>();

            using var app = FailingRouteMock.AddTo(factory);

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(FailingRouteMock.Route);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That(reply.Headers.CacheControl?.NoStore).IsTrue();
            await Assert.That(reply.Headers.CacheControl?.Public).IsFalse();
            await Assert.That(reply.Headers.CacheControl?.MaxAge).IsNull();
        }
    }
}
