using System;
using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// Stand-in routes that fail. One always fails, added only to the apps <see cref="NoStoreTests"/>
    /// and <see cref="WebsiteListTests"/> start, so the reply the shared library's error handling
    /// writes can be read. The other records a failure with long values on its request's span, added
    /// only to an app <see cref="NodeCollectorTraceTests"/> starts, so what the node collector is
    /// sent of it can be read. The template has no route that fails on purpose. The ApiController
    /// attribute makes it a controller without the Controller ending a real one has.
    /// </summary>
    [ApiController]
    [ApiVersion("1.0")]
    public class FailingRouteMock : ControllerBase
    {
        public const string Route = "v1/fails";
        public const string RouteWithALongStack = "v1/fails/with-a-long-stack";

        /// <summary>
        /// The attribute the second route writes a long value in.
        /// </summary>
        public const string LongAttribute = "order.note";

        private const int LongValueLength = 10_000;

        /// <summary>
        /// The app the given factory starts, with this route added to it.
        /// </summary>
        public static WebApplicationFactory<Program> AddTo(WebApplicationFactory<Program> factory)
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddControllers().AddApplicationPart(typeof(FailingRouteMock).Assembly)
                )
            );
        }

        [HttpGet("fails")]
        [MapToApiVersion("1.0")]
        public IActionResult Fail()
        {
            throw new InvalidOperationException("This route fails on purpose.");
        }

        [HttpGet("fails/with-a-long-stack")]
        [MapToApiVersion("1.0")]
        public IActionResult RecordALongFailure()
        {
            var longValue = new string('v', LongValueLength);

            var span = Activity.Current;

            span.AddException(new LongStackExceptionMock(longValue));

            span.SetTag(LongAttribute, longValue);

            span.SetStatus(ActivityStatusCode.Error, longValue);

            return Ok();
        }
    }
}
