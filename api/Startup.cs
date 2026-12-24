using CommonLibrary;
using CommonLibrary.Abstract;
using CommonLibrary.Attributes;
using CommonLibrary.Extensions;
using CommonLibrary.Health;
using CommonLibrary.Repository.Abstract;
using CommonLibrary.Services;
using CommonLibrary.Utils;
using FluentValidation.AspNetCore;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi.Models;
using RepoUniquePascalIdentifier.Configuration;
using RepoUniquePascalIdentifier.Health;
using Serilog;
using Serilog.Events;
using System;
using System.Data.Common;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RepoUniquePascalIdentifier
{
    public partial class Startup
    {
        private const string CorsPolicyName = "CORSPolicy";

        // The websites whose pages may call this app from a browser, read once at start-up.
        private string[] allowedOrigins = [];

        public IConfiguration Configuration { get; }
        public IWebHostEnvironment CurrentEnvironment { get; set; }

        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public void ConfigureServices(IServiceCollection services)
        {
            AppSettings appSettings = SetupConfiguration(services);

            SetupMonitoring(services, appSettings);

            SetupTraces(services);

            // AllowedOrigins is a comma-separated list, empty by default. With no website listed the
            // app registers no CORS handling and sends no origin header, so a browser page on
            // another website cannot read its replies. Listed websites may use any method and any
            // header, never credentials: Pellerex tokens travel in the Authorization header.
            this.allowedOrigins = appSettings.AllowedOrigins.IsFull()
                ? appSettings.AllowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];

            if (this.allowedOrigins.IsFull())
            {
                services.AddCors(options =>
                {
                    options.AddPolicy(CorsPolicyName,
                    builder =>
                    {
                        builder.WithOrigins(this.allowedOrigins)
                            .AllowAnyHeader()
                            .AllowAnyMethod();
                    });
                });
            }

            SetupDI(appSettings, services);

            services.AddResponseCompression(options =>
            {
                options.Providers.Add<BrotliCompressionProvider>();
                options.Providers.Add<GzipCompressionProvider>();
            });

            // The health test (CommonLibrary) runs every check tagged as tested, when the app
            // starts and then once a minute, and the three health addresses answer from its last
            // result. False means they answer what the test found. The template has nothing to
            // test, so every test passes. Add a check for each thing this app cannot work without,
            // such as its database, to what AddHealthTest returns, and give it the tested tag: a
            // check without the tag is never run. With a check class of the app's own:
            //
            //     services.AddHealthTest(false)
            //         .AddCheck<DatabaseHealthCheck>("database", tags: new[] { CommonLibrary.Constants.Health.TestedTag });
            services.AddHealthTest(false);

            ConfigureVersioning(services);

            ConfigureSwagger(services);

            ConfigureFluentValidation(services);
        }

        private static void ConfigureFluentValidation(IServiceCollection services)
        {
            services.AddMvcCore()
                .AddApiExplorer();

            services.Configure<ApiBehaviorOptions>(options =>
            {
                options.SuppressModelStateInvalidFilter = true;
            });

            services.AddControllers(options =>
            {
                options.Filters.Add(typeof(ValidateModelStateAttribute));
            })
            .AddFluentValidation(fv => fv.RegisterValidatorsFromAssemblyContaining<Startup>());
        }

        private void SetupMonitoring(IServiceCollection services, AppSettings appSettings)
        {
            services.AddApplicationInsightsTelemetry(options =>
            {
                options.ConnectionString = appSettings.Monitoring.AzureApplicationConnectionString;
            });

            // Keeps the health traffic out of Application Insights: the request record of each
            // call to a health address, and the records of the calls the health test itself makes.
            // The health test's own log line already says what was tested and how long it took.
            services.AddApplicationInsightsTelemetryProcessor<HealthTelemetryProcessor>();

            // Request records and outgoing call records are sent without the query text of their
            // address: no log holds a query string. A singleton: the library keeps one list of
            // initializers for the app, and the initializer holds no state.
            services.AddSingleton<ITelemetryInitializer, QueryTextRemovingTelemetryInitializer>();

            // Every record names the app as its cloud role, so the monitor can tell which app sent
            // it. A singleton, as the one above. The log lines are named in LoggingConfigurations:
            // they reach the log store through a telemetry configuration of their own.
            services.AddSingleton<ITelemetryInitializer, CloudRoleNameTelemetryInitializer>();
        }

        private void ConfigureVersioning(IServiceCollection services)
        {
            services.AddControllersWithViews(o =>
            {
                o.UseGeneralRoutePrefix("/v{version:apiVersion}");
            }).AddJsonOptions(options =>
            {
                // How deep a request body may nest, objects and lists both counted: far more than
                // an ordinary request needs, and a body nested past it is refused with 400. It
                // stays well under 32, where ASP.NET Core's own check of the request model gives
                // up and the caller would get a 500. It holds for replies too, so one that loops
                // back to itself fails instead of never ending.
                options.JsonSerializerOptions.MaxDepth = 16;
                // Names are in camelCase, a dictionary's keys too, as in the other-language
                // scaffolds. A value that is null is left out, and one that is zero or false is
                // sent.
                options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.JsonSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            });

            services.AddApiVersioning(o => o.ReportApiVersions = true);

            services.AddVersionedApiExplorer(
                options =>
                {
                    // add the versioned api explorer, which also adds IApiVersionDescriptionProvider service
                    // note: the specified format code will format the version as "'v'major[.minor][-status]"
                    options.GroupNameFormat = "'v'VVV";
                    // note: this option is only necessary when versioning by url segment. the SubstitutionFormat
                    // can also be used to control the format of the API version in route templates
                    options.SubstituteApiVersionInUrl = true;
                });
        }

        private void ConfigureSwagger(IServiceCollection services)
        {
            services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo 
                { 
                    Title = "RepoUniquePascalIdentifier API", 
                    Version = "v1",
                    Description = "Pellerex API for RepoUniquePascalIdentifier"
                });

                // Include XML comments if available
                var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
                var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
                if (File.Exists(xmlPath))
                {
                    c.IncludeXmlComments(xmlPath);
                }
            });
        }

        private AppSettings SetupConfiguration(IServiceCollection services)
        {
            var appSettings = BuildConfiguration().Get<AppSettings>();
            services.AddSingleton(appSettings);

            // The app's secrets, read once, when the app starts: a controller takes AppSecrets and
            // reads nothing on a request. They come from the host's configuration, the only one
            // that holds the vault's files and a developer's own secrets (Program).
            services.AddSingleton(Configuration.Get<AppSecrets>());

            return appSettings;
        }

        /// <summary>
        /// The settings of the environment this API runs in: the base file, then the environment's
        /// own file, then environment variables. The logger reads them from here too
        /// (LoggingConfigurations), so it sends log messages where the requests are sent.
        /// </summary>
        public static IConfiguration BuildConfiguration()
        {
            var environmentName = Environment.GetEnvironmentVariable(Constants.EnvironmentVariable);

            return new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", false)
                .AddJsonFile($"appsettings.{environmentName}.json", optional: true)
                .AddEnvironmentVariables()
                .Build();
        }

        private void SetupDI(AppSettings settings, IServiceCollection services)
        {
            //Functions
            services.AddScoped<RequestContext>();
            services.AddScoped<INetworkingService, NetworkingServices>();

            services.AddHttpClient("LanguageProcessingApi", c =>
            {
                c.DefaultRequestHeaders.Add("User-Agent", "Pellerex.ManagedApiService.SampleApi");
                c.DefaultRequestHeaders.Add("Connection", "Keep-Alive");
                c.Timeout = TimeSpan.FromMinutes(1);
            });

            services.AddSingleton<IActionContextAccessor, ActionContextAccessor>();

            // The driver of SQL Server, the database Pellerex sets up for an app: the database
            // check opens its connection with it. A singleton: the driver keeps one factory for
            // the process, SqlClientFactory.Instance, which holds no state.
            services.AddSingleton<DbProviderFactory>(SqlClientFactory.Instance);
            services.AddTransient<IDatabaseCheckService, DatabaseCheckService>();
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            CurrentEnvironment = env;

            app.UseResponseCompression();

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
                app.UseSwagger();
                app.UseSwaggerUI(c =>
                {
                    c.SwaggerEndpoint("/swagger/v1/swagger.json", "RepoUniquePascalIdentifier API v1");
                    c.RoutePrefix = "swagger"; // Set Swagger UI at /swagger
                });
            }
            else
            {
            }

            //Below order matters
            app.UseRouting();

            NameRequestsForTheNodeCollector(app);

            // Every reply, health and error replies included, tells browsers and proxies to keep
            // no copy: a reply can carry the data of a signed-in tenant, organisation or person.
            // It comes before the website list, whose CORS handling answers a browser's preflight
            // check itself, so that answer says no-store too.
            app.Use(async (context, next) =>
            {
                context.Response.GetTypedHeaders().CacheControl =
                    new Microsoft.Net.Http.Headers.CacheControlHeaderValue()
                    {
                        NoStore = true
                    };
                context.Response.Headers[Microsoft.Net.Http.Headers.HeaderNames.Vary] =
                    new string[] { "Accept-Encoding" };

                await next();
            });

            if (this.allowedOrigins.IsFull())
            {
                app.UseCors(CorsPolicyName);
            }

            app.UseSerilogRequestLogging(options =>
            {
                // A call to a health address writes no request line: Kubernetes makes one every
                // minute, and the health test writes its own line. Verbose is below the level the
                // log keeps. Every other call is given the level Serilog itself gives it.
                var serilogDefaultGetLevel = options.GetLevel;

                options.GetLevel = (httpContext, elapsed, exception) =>
                {
                    if (httpContext.Request.Path.IsHealthTestAddress())
                    {
                        return LogEventLevel.Verbose;
                    }

                    return serilogDefaultGetLevel(httpContext, elapsed, exception);
                };
            });

            app.UseMiddleware<LogContextEnrichment>();

            app.ConfigureCustomExceptionMiddleware();

            app.UseEndpoints(endpoints =>
            {
                // /health/startup, /health/live and /health/ready. Each answers one word from the
                // health test's last result, Healthy (200) or Unhealthy (503). Anyone can call
                // them, so what failed and why goes to the health test's log line only. Microsoft's
                // health check service would add an Error line for every Unhealthy answer, which
                // appsettings.json keeps out (Serilog:MinimumLevel:Override).
                endpoints.MapHealthTestAddresses();

                // /health/database: whether the app reaches its database, which Pellerex's switch
                // job asks before it moves the app's traffic here. It is not one of the health
                // tests above, so a database that is down never restarts the app or takes it out
                // of traffic. A call to it writes a request line, as other calls do.
                endpoints.MapDatabaseCheckAddress();

                endpoints.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");
            });
        }
    }
}