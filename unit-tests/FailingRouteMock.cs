using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in route that always fails, added only to the apps <see cref="NoStoreTests"/> and
    /// <see cref="WebsiteListTests"/> start, so the reply the shared library's error handling writes
    /// can be read. The template has no route that fails on purpose. The ApiController attribute
    /// makes it a controller without the Controller ending a real one has.
    /// </summary>
    [ApiController]
    [ApiVersion("1.0")]
    public class FailingRouteMock : ControllerBase
    {
        public const string Route = "v1/fails";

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
    }
}
