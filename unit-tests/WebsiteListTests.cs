using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Net.Http.Headers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The websites whose pages may call the app from a browser (CORS). The list is the
    /// AllowedOrigins setting, empty in the settings the template ships, and a deployment can set it
    /// through the environment variable of the same name, which is how a test lists a website. The
    /// tests that list a website or read the list never run at the same time, so each one sees the
    /// list it expects, and a test that lists one puts back the value the variable had before.
    /// </summary>
    [NotInParallel(WebsiteListSetting)]
    public class WebsiteListTests
    {
        public const string WebsiteListSetting = "AllowedOrigins";

        private const string SampleRoute = "v1/hello";
        private const string ListedWebsite = "https://orders.example.com";
        private const string OtherWebsite = "https://example.com";

        [Test]
        public async Task Reply_CarriesNoOriginHeader_WhenNoWebsiteIsListed()
        {
            using var factory = new WebApplicationFactory<Program>();

            using var client = factory.CreateClient();

            using var reply = await SendFromWebsite(client, OtherWebsite);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(reply.Headers.Contains(HeaderNames.AccessControlAllowOrigin)).IsFalse();
        }

        [Test]
        public async Task Reply_AllowsOnlyTheListedWebsite_WhenOneWebsiteIsListed()
        {
            var websiteListBefore = Environment.GetEnvironmentVariable(WebsiteListSetting);

            Environment.SetEnvironmentVariable(WebsiteListSetting, $" {ListedWebsite} ,");

            try
            {
                using var factory = new WebApplicationFactory<Program>();

                using var client = factory.CreateClient();

                using var listedReply = await SendFromWebsite(client, ListedWebsite);

                using var otherReply = await SendFromWebsite(client, OtherWebsite);

                await Assert
                    .That(listedReply.Headers.GetValues(HeaderNames.AccessControlAllowOrigin))
                    .IsEquivalentTo([ListedWebsite]);
                await Assert
                    .That(listedReply.Headers.Contains(HeaderNames.AccessControlAllowCredentials))
                    .IsFalse()
                    .Because("Pellerex tokens travel in the Authorization header, never in cookies");
                await Assert.That(otherReply.Headers.Contains(HeaderNames.AccessControlAllowOrigin)).IsFalse();
            }
            finally
            {
                Environment.SetEnvironmentVariable(WebsiteListSetting, websiteListBefore);
            }
        }

        // Before a call that sends the Authorization header, a browser asks first with an OPTIONS
        // call (a preflight check), which the CORS handling answers itself.
        [Test]
        public async Task PreflightReply_SaysNoStore_WhenTheListedWebsiteAsks()
        {
            var websiteListBefore = Environment.GetEnvironmentVariable(WebsiteListSetting);

            Environment.SetEnvironmentVariable(WebsiteListSetting, ListedWebsite);

            try
            {
                using var factory = new WebApplicationFactory<Program>();

                using var client = factory.CreateClient();

                using var preflight = new HttpRequestMessage(HttpMethod.Options, SampleRoute);

                preflight.Headers.Add(HeaderNames.Origin, ListedWebsite);
                preflight.Headers.Add(HeaderNames.AccessControlRequestMethod, HttpMethod.Post.Method);
                preflight.Headers.Add(HeaderNames.AccessControlRequestHeaders, HeaderNames.Authorization);

                using var reply = await client.SendAsync(preflight);

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
                await Assert
                    .That(reply.Headers.GetValues(HeaderNames.AccessControlAllowOrigin))
                    .IsEquivalentTo([ListedWebsite]);
                await Assert.That(reply.Headers.CacheControl?.NoStore).IsTrue();
            }
            finally
            {
                Environment.SetEnvironmentVariable(WebsiteListSetting, websiteListBefore);
            }
        }

        // The shared library's error handling writes the reply when a route fails. Up to its
        // release 1.8.12 it added an any-website origin header to that reply, whatever the list.
        [Test]
        public async Task ErrorReply_CarriesTheOriginHeaderOnlyForAListedWebsite_WhenARouteFails()
        {
            using var factory = new WebApplicationFactory<Program>();

            using (var appWithNoWebsiteListed = FailingRouteMock.AddTo(factory))
            {
                using var client = appWithNoWebsiteListed.CreateClient();

                using var reply = await SendFromWebsite(client, OtherWebsite, FailingRouteMock.Route);

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
                await Assert.That(reply.Headers.Contains(HeaderNames.AccessControlAllowOrigin)).IsFalse();
            }

            var websiteListBefore = Environment.GetEnvironmentVariable(WebsiteListSetting);

            Environment.SetEnvironmentVariable(WebsiteListSetting, ListedWebsite);

            try
            {
                using var appWithOneWebsiteListed = FailingRouteMock.AddTo(factory);

                using var client = appWithOneWebsiteListed.CreateClient();

                using var listedReply = await SendFromWebsite(client, ListedWebsite, FailingRouteMock.Route);

                using var otherReply = await SendFromWebsite(client, OtherWebsite, FailingRouteMock.Route);

                await Assert.That(listedReply.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
                await Assert
                    .That(listedReply.Headers.GetValues(HeaderNames.AccessControlAllowOrigin))
                    .IsEquivalentTo([ListedWebsite]);
                await Assert.That(otherReply.Headers.Contains(HeaderNames.AccessControlAllowOrigin)).IsFalse();
            }
            finally
            {
                Environment.SetEnvironmentVariable(WebsiteListSetting, websiteListBefore);
            }
        }

        // The call a browser page on the given website makes: the browser names the website in the
        // Origin header.
        private static async Task<HttpResponseMessage> SendFromWebsite(
            HttpClient client,
            string website,
            string route = SampleRoute
        )
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, route);

            request.Headers.Add(HeaderNames.Origin, website);

            return await client.SendAsync(request);
        }
    }
}
