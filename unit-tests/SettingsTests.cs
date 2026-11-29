using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The app's settings, which <see cref="Startup.BuildConfiguration"/> reads from the settings
    /// file the app ships with, then the environment's own file, then the environment variables a
    /// deployment sets. The host reads the same files in the same order (<see cref="Program"/>),
    /// and each environment reads only its own file, named in the case the chart sets the
    /// environment in (infrastructure/Helm), since the disk of a deployed app tells upper from
    /// lower case.
    /// </summary>
    public class SettingsTests
    {
        // Written as the chart sets it (infrastructure/Helm), in the same case.
        private const string StagingEnvironment = "Staging";
        private const string SettingsFilePrefix = "appsettings";
        private const string SharedSettingsFile = "appsettings.json";
        private const string ProductionSettingsFile = "appsettings.Production.json";
        private const string TextLogFileKey = "Serilog:WriteTo:1:Args:path";
        private const string JsonLogFileKey = "Serilog:WriteTo:2:Args:path";

        // Reads the website list, which WebsiteListTests changes for a moment.
        [Test]
        [NotInParallel(WebsiteListTests.WebsiteListSetting)]
        public async Task WebsiteList_IsEmpty_WhenTheAppReadsTheSettingsItShipsWith()
        {
            var settings = Startup.BuildConfiguration().Get<AppSettings>();

            await Assert.That(settings.AllowedOrigins).IsEqualTo(string.Empty);
        }

        [Test]
        public async Task ProductionSettingsFile_IsNotRead_WhenTheAppRunsInStaging()
        {
            using var factory = new WebApplicationFactory<Program>();

            using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment(StagingEnvironment));

            var settings = (IConfigurationRoot)app.Services.GetRequiredService<IConfiguration>();

            // The app's own settings files; the test host adds settings files of its own.
            var settingsFilesRead = settings.Providers
                .OfType<FileConfigurationProvider>()
                .Select(provider => provider.Source.Path)
                .Where(path => path.StartsWith(SettingsFilePrefix, StringComparison.Ordinal))
                .ToArray();

            await Assert.That(settingsFilesRead).DoesNotContain(ProductionSettingsFile);
            await Assert
                .That(string.Join(", ", settingsFilesRead))
                .IsEqualTo($"{SharedSettingsFile}, appsettings.Staging.json");
        }

        // The environment names are written as the chart sets them (infrastructure/Helm), in the
        // same case, since the settings file is found by that name.
        [Test]
        [Arguments("Production")]
        [Arguments("Staging")]
        [Arguments("QualityAssurance")]
        public async Task LogFiles_GoToTheWritableLogFolder_WhenTheAppRunsInADeployedEnvironment(string environment)
        {
            using var factory = new WebApplicationFactory<Program>();

            using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));

            var settings = app.Services.GetRequiredService<IConfiguration>();

            await Assert.That(settings[TextLogFileKey]).IsEqualTo("/var/log/app/log-.log");
            await Assert.That(settings[JsonLogFileKey]).IsEqualTo("/var/log/app/log-.json");
        }

        [Test]
        public async Task LogFiles_StayUnderTheAppFolder_WhenTheAppRunsOnTheDeveloperComputer()
        {
            using var factory = new WebApplicationFactory<Program>();

            var settings = factory.Services.GetRequiredService<IConfiguration>();

            await Assert.That(settings[TextLogFileKey]).IsEqualTo("Logs/log-.log");
            await Assert.That(settings[JsonLogFileKey]).IsEqualTo("Logs/log-.json");
        }
    }
}
