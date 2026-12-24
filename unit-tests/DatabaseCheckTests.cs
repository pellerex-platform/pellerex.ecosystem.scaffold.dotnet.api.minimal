using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using RepoUniquePascalIdentifier.Health;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The database check, which Pellerex's switch job asks before it moves the app's traffic to
    /// this copy: one address beside the health addresses, which answers in one word whether the
    /// app reaches its database. The app runs in memory from its own <see cref="Program"/> and
    /// <see cref="Startup"/>, given its connection string as a secret. Most tests hand it a
    /// stand-in for the SQL Server driver, <see cref="DatabaseDriverMock"/>, whose database answers,
    /// refuses or fails as the test says, and which reads the connection string with SQL Server's
    /// own reader. The tests of the time limit and of the log line keep the real driver and point
    /// it at an address on this computer where no database answers: one that takes the connection
    /// and never replies, one where nothing listens, and a connection string the driver cannot
    /// read. No answer and no log line names the server, the database, the user or the password.
    /// </summary>
    public class DatabaseCheckTests
    {
        private const string DatabaseCheckRoute = "health/database";
        private const string StartupRoute = "health/startup";
        private const string LiveRoute = "health/live";
        private const string ReadyRoute = "health/ready";

        // The parts of the app's connection string that no answer and no log line may hold. The
        // password holds the signs Pellerex's own passwords may hold, an equals sign among them.
        private const string ServerName = "tezt-database.invalid";
        private const string DatabaseName = "tezt-orders";
        private const string UserName = "tezt-user";
        private const string Password = "tezt=password!#%^&*-_+not-real";

        // The server the app's connection string names, with SQL Server's own port.
        private const string ServerAddress = $"{ServerName},1433";

        // The connection string's own time limit, in seconds, as Pellerex writes it for an app.
        private const int PellerexConnectionTimeLimitSeconds = 30;

        // The shortest time limit the driver takes, so that it gives up on an address where nothing
        // listens before the database check's own limit does.
        private const int ShortestConnectionTimeLimitSeconds = 1;

        // The driver opens only a few new connections at a time, a single one on a computer with one
        // processor, and a connection waiting for its turn uses up its own time limit. There the
        // test whose database never answers would hold the one turn, so the tests that open a
        // connection with the real driver never run at the same time.
        private const string OneRealConnectionAtATime = "OneRealConnectionAtATime";

        // Where the template's settings set the level of the lines the log keeps.
        private const string LogLevelsSection = "Serilog:MinimumLevel";

        // The name the log gives the class a line was written by.
        private const string SourceLogProperty = "SourceContext";

        // The name the request log gives the path of the call a line is about.
        private const string RequestPathLogProperty = "RequestPath";

        // A time the check may take beyond its limit, for the reply to travel and the app to answer.
        private static readonly TimeSpan TimeAllowedBeyondTheLimit = TimeSpan.FromSeconds(3);

        // A timer may fire a moment before the time a stopwatch reads.
        private static readonly TimeSpan TimerTolerance = TimeSpan.FromMilliseconds(50);

        // A failure of the query that names the server and the database.
        private const string FailureThatNamesTheDatabase =
            $"The query failed on server {ServerName}, database {DatabaseName}";

        // The refusal of a database that is down.
        private const string RefusalOfADatabaseThatIsDown = "The server is down";

        // A connection string the driver cannot read, which holds the password.
        private const string UnreadableConnectionString =
            $"Server=tcp:{ServerAddress};Password={Password};this is not a setting";

        // An app made without a database has no connection string setting at all: Pellerex puts
        // one in the app's vault only when it makes a database with the app. An empty one counts
        // the same.
        private const string NoConnectionString = null;
        private const string EmptyConnectionString = "";

        private static readonly string SecretName = nameof(AppSecrets.DbConnectionString);

        // The app's connection string, in the form Pellerex writes it.
        private static readonly string TheAppsConnectionString = AConnectionStringTo(ServerAddress);

        // The app's connection string with its parts named by their other names, as the template's
        // own local set-up writes them (start/setup-secrets.sh).
        private static readonly string TheAppsConnectionStringInOtherWords =
            $"Data Source=tcp:{ServerAddress};Database={DatabaseName};User Id={UserName};Password={Password};Encrypt=True;";

        // A refusal that names the server, the database, the user and the connection string, as
        // SQL Server's own texts may.
        private static readonly string RefusalThatNamesTheDatabase =
            $"Login failed for user {UserName} on server {ServerName}, database {DatabaseName}, for {TheAppsConnectionString}";

        private static readonly string SourceOfTheChecksLines =
            typeof(DatabaseCheckService).FullName;

        [Test]
        public async Task DatabaseCheck_AnswersReached_WhenTheDatabaseAnswersTheQuery()
        {
            var driver = new DatabaseDriverMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, TheAppsConnectionString),
                driver
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"reached\"}");
            await Assert
                .That(reply.Content.Headers.ContentType?.MediaType)
                .IsEqualTo("application/json");
        }

        // The check opens a connection of its own, never one the app's pool already holds, so a
        // password changed since the app's last call is found, and opens it once, without the
        // driver's own second try 10 seconds later, so a refusal the database gives is logged as
        // that refusal and not as a wait that ran out. The connection stays encrypted with the
        // server's certificate checked, the password reaches the driver whole, and the check runs
        // one query that reads no table and saves nothing.
        [Test]
        public async Task DatabaseCheck_OpensOneNewEncryptedConnectionToTheAppsDatabaseAndRunsOneReadOnlyQuery_WhenCalled()
        {
            var driver = new DatabaseDriverMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, TheAppsConnectionString),
                driver
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            var connectionOpened = new SqlConnectionStringBuilder(
                driver.ConnectionStringsAsked.Single()
            );

            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(1);
            await Assert
                .That(connectionOpened.DataSource)
                .IsEqualTo("tcp:tezt-database.invalid,1433");
            await Assert.That(connectionOpened.InitialCatalog).IsEqualTo("tezt-orders");
            await Assert.That(connectionOpened.UserID).IsEqualTo("tezt-user");
            await Assert
                .That(connectionOpened.Password)
                .IsEqualTo("tezt=password!#%^&*-_+not-real");
            await Assert.That(connectionOpened.Pooling).IsFalse();
            await Assert.That(connectionOpened.ConnectRetryCount).IsEqualTo(0);
            await Assert
                .That(connectionOpened.Encrypt)
                .IsEqualTo(SqlConnectionEncryptOption.Mandatory);
            await Assert.That(connectionOpened.TrustServerCertificate).IsFalse();
            await Assert.That(string.Join(", ", driver.QueriesRun)).IsEqualTo("SELECT 1");
        }

        // The template's own local set-up names the server, the database and the user by their
        // other names (Data Source, Database, User Id), which the driver reads as the same parts.
        [Test]
        public async Task DatabaseCheck_SignsInAndAnswersReached_WhenTheConnectionStringNamesItsPartsByTheirOtherNames()
        {
            var driver = new DatabaseDriverMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, TheAppsConnectionStringInOtherWords),
                driver
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"reached\"}");
            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(1);
        }

        // Without its database the driver would sign in to the login's default database, and
        // without the others it could not sign in: the check asks nothing and says which part the
        // string leaves out, by its name, never a value.
        [Test]
        [Arguments(
            "Server",
            "Warning: Database check: the database was not reached (the connection string names no Server)"
        )]
        [Arguments(
            "Initial Catalog",
            "Warning: Database check: the database was not reached (the connection string names no Initial Catalog)"
        )]
        [Arguments(
            "User ID",
            "Warning: Database check: the database was not reached (the connection string names no User ID)"
        )]
        [Arguments(
            "Password",
            "Warning: Database check: the database was not reached (the connection string names no Password)"
        )]
        public async Task DatabaseCheck_AnswersNotReachedWithoutSigningIn_WhenTheConnectionStringLeavesOutAPartItSignsInWith(
            string partLeftOut,
            string expectedLine
        )
        {
            var driver = new DatabaseDriverMock();

            var lines = new LogSinkMock();

            using var log = TheTemplatesLogWritingTo(lines);

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheLog(
                WithTheDriver(
                    WithTheConnectionString(factory, TheAppsConnectionStringWithout(partLeftOut)),
                    driver
                ),
                log
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(0);
            await Assert.That(string.Join(" | ", TheChecksLines(lines))).IsEqualTo(expectedLine);
        }

        // The database's refusal names the server, the database, the user and the connection
        // string, as SQL Server's own texts may: the answer holds none of it, and the line gives
        // only the kind of failure, never the driver's text.
        [Test]
        public async Task DatabaseCheck_AnswersNotReachedAndNamesNoPartOfTheDatabase_WhenTheDatabaseRefusesTheSignIn()
        {
            var driver = new DatabaseDriverMock(
                refusalOfTheConnection: new DatabaseRefusalMock(RefusalThatNamesTheDatabase)
            );

            var lines = new LogSinkMock();

            using var log = TheTemplatesLogWritingTo(lines);

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheLog(
                WithTheDriver(WithTheConnectionString(factory, TheAppsConnectionString), driver),
                log
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert
                .That(string.Join(" | ", TheChecksLines(lines)))
                .IsEqualTo(
                    "Warning: Database check: the database was not reached (DatabaseRefusalMock)"
                );
        }

        // An app owner may give the connection string a shorter time limit than the check's own.
        // When it runs out while the driver is still busy opening other connections, the driver
        // throws a TimeoutException, which is not one of its database failures.
        [Test]
        public async Task DatabaseCheck_AnswersNotReached_WhenTheDriverGivesUpBeforeItsTurnToConnect()
        {
            var driver = new DatabaseDriverMock(
                refusalOfTheConnection: new TimeoutException(RefusalThatNamesTheDatabase)
            );

            var lines = new LogSinkMock();

            using var log = TheTemplatesLogWritingTo(lines);

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheLog(
                WithTheDriver(WithTheConnectionString(factory, TheAppsConnectionString), driver),
                log
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert
                .That(string.Join(" | ", TheChecksLines(lines)))
                .IsEqualTo(
                    "Warning: Database check: the database was not reached (TimeoutException)"
                );
        }

        [Test]
        public async Task DatabaseCheck_AnswersNotReachedAndNothingMore_WhenTheQueryFails()
        {
            var driver = new DatabaseDriverMock(
                failureOfTheQuery: new DatabaseRefusalMock(FailureThatNamesTheDatabase)
            );

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, TheAppsConnectionString),
                driver
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert.That(driver.QueriesRun.Count).IsEqualTo(1);
        }

        // SQL Server's real driver is pointed at a server that takes the connection and never
        // replies, with the connection string's own time limit of 30 seconds: the check's own five
        // seconds end the wait.
        [Test]
        [NotInParallel(OneRealConnectionAtATime)]
        public async Task DatabaseCheck_AnswersNotReachedAfterFiveSeconds_WhenTheDatabaseNeverAnswers()
        {
            var silentDatabase = new TcpListener(IPAddress.Loopback, 0);

            silentDatabase.Start();

            try
            {
                var lines = new LogSinkMock();

                using var log = TheTemplatesLogWritingTo(lines);

                using var factory = new WebApplicationFactory<Program>();

                using var app = WithTheLog(
                    WithTheConnectionString(
                        factory,
                        AConnectionStringTo(AddressOf(silentDatabase))
                    ),
                    log
                );

                using var client = app.CreateClient();

                var watch = Stopwatch.StartNew();

                using var reply = await client.GetAsync(DatabaseCheckRoute);

                var timeTaken = watch.Elapsed;

                await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
                await Assert
                    .That(await reply.Content.ReadAsStringAsync())
                    .IsEqualTo("{\"database\":\"not-reached\"}");
                await Assert
                    .That(timeTaken)
                    .IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(5) - TimerTolerance);
                await Assert
                    .That(timeTaken)
                    .IsLessThan(TimeSpan.FromSeconds(5) + TimeAllowedBeyondTheLimit);
                await Assert
                    .That(string.Join(" | ", TheChecksLines(lines)))
                    .IsEqualTo(
                        "Warning: Database check: the database did not answer within 5 seconds"
                    );
            }
            finally
            {
                silentDatabase.Stop();
            }
        }

        // SQL Server's real driver finds nothing at the address and gives up on its own, so the
        // line gives SQL Server's error number, and none of the driver's text, which names the
        // server.
        [Test]
        [NotInParallel(OneRealConnectionAtATime)]
        public async Task DatabaseCheck_WritesOneWarningWithTheSqlErrorNumberAndNoPartOfTheDatabase_WhenNothingAnswersAtTheDatabasesAddress()
        {
            var addressWhereNothingListens = AnAddressWhereNothingListens();

            var connectionString = AConnectionStringTo(
                addressWhereNothingListens,
                ShortestConnectionTimeLimitSeconds
            );

            var lines = new LogSinkMock();

            using var log = TheTemplatesLogWritingTo(lines);

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheLog(WithTheConnectionString(factory, connectionString), log);

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            var checksLines = TheChecksLines(lines);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert.That(checksLines.Count).IsEqualTo(1);
            await Assert
                .That(checksLines.Single())
                .StartsWith("Warning: Database check: the database was not reached (SQL error ");
            await Assert.That(checksLines.Single()).EndsWith(")");
            await Assert.That(checksLines.Single()).DoesNotContain(addressWhereNothingListens);
            await Assert.That(checksLines.Single()).DoesNotContain(DatabaseName);
            await Assert.That(checksLines.Single()).DoesNotContain(UserName);
            await Assert.That(checksLines.Single()).DoesNotContain(Password);
        }

        // The driver cannot read the connection string, which holds the password: the answer and
        // the line hold neither.
        [Test]
        public async Task DatabaseCheck_AnswersNotReachedAndWritesNoPassword_WhenTheConnectionStringCannotBeRead()
        {
            var lines = new LogSinkMock();

            using var log = TheTemplatesLogWritingTo(lines);

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheLog(
                WithTheConnectionString(factory, UnreadableConnectionString),
                log
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            var checksLines = TheChecksLines(lines);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"not-reached\"}");
            await Assert
                .That(string.Join(" | ", checksLines))
                .IsEqualTo(
                    "Warning: Database check: the database was not reached (the connection string could not be read)"
                );
        }

        [Test]
        [Arguments(NoConnectionString)]
        [Arguments(EmptyConnectionString)]
        public async Task DatabaseCheck_AnswersNoneAndAsksNoDatabase_WhenTheAppHasNoConnectionString(
            string connectionString
        )
        {
            var driver = new DatabaseDriverMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, connectionString),
                driver
            );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert
                .That(await reply.Content.ReadAsStringAsync())
                .IsEqualTo("{\"database\":\"none\"}");
            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(0);
        }

        // The database refuses every connection. The health test has run once and the three
        // health addresses answer as before, without having asked the database: only the call to
        // the database check does.
        [Test]
        public async Task HealthRoutes_AnswerHealthyAndAskNoDatabase_WhileTheDatabaseIsDown()
        {
            var driver = new DatabaseDriverMock(
                refusalOfTheConnection: new DatabaseRefusalMock(RefusalOfADatabaseThatIsDown)
            );

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheDriver(
                WithTheConnectionString(factory, TheAppsConnectionString),
                driver
            );

            using var client = app.CreateClient();

            await HealthRouteTests.WaitForTheFirstHealthTestAsync(client);

            foreach (var route in new[] { StartupRoute, LiveRoute, ReadyRoute })
            {
                using var healthReply = await client.GetAsync(route);

                await Assert
                    .That(healthReply.StatusCode)
                    .IsEqualTo(HttpStatusCode.OK)
                    .Because(route);
                await Assert
                    .That(await healthReply.Content.ReadAsStringAsync())
                    .IsEqualTo("Healthy")
                    .Because(route);
            }

            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(0);

            using var checkReply = await client.GetAsync(DatabaseCheckRoute);

            await Assert.That(checkReply.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(driver.ConnectionStringsAsked.Count).IsEqualTo(1);
        }

        // Unlike a call to the three health addresses, a call to the database check is the
        // switch job's, made rarely, so it keeps its request line, read when a move is refused.
        [Test]
        public async Task RequestLine_IsWritten_WhenTheDatabaseCheckIsCalled()
        {
            var requestLines = new LogSinkMock();

            using var requestLog = new LoggerConfiguration()
                .WriteTo.Sink(requestLines)
                .CreateLogger();

            using var factory = new WebApplicationFactory<Program>();

            using var app = WithTheConnectionString(factory, string.Empty)
                .WithWebHostBuilder(builder =>
                    builder.ConfigureTestServices(services =>
                        services.Configure<RequestLoggingOptions>(options =>
                            options.Logger = requestLog
                        )
                    )
                );

            using var client = app.CreateClient();

            using var reply = await client.GetAsync(DatabaseCheckRoute);

            var requestLine = await requestLines.WaitForLineAsync(line =>
                PathOf(line) == $"/{DatabaseCheckRoute}"
            );

            await Assert.That(requestLine?.Level).IsEqualTo(LogEventLevel.Information);
        }

        // The telemetry library records for one app at a time in a process, so this test never
        // runs while another test has its app recorded. The call carries a trace id of its own,
        // and only the records of that trace are read.
        [Test]
        [NotInParallel(QueryTextRemovingTelemetryInitializerTests.OneAppRecordedAtATime)]
        public async Task RequestRecord_IsKept_WhenTheDatabaseCheckIsCalled()
        {
            var channel = new TelemetryChannelMock();

            using var factory = new WebApplicationFactory<Program>();

            using var app = QueryTextRemovingTelemetryInitializerTests.WithRecordsKeptIn(
                WithTheConnectionString(factory, string.Empty),
                channel
            );

            using var client = app.CreateClient();

            var traceIdOfTheCall = ActivityTraceId.CreateRandom();

            using var request = new HttpRequestMessage(HttpMethod.Get, DatabaseCheckRoute);

            request.Headers.Add(
                HeaderNames.TraceParent,
                QueryTextRemovingTelemetryInitializerTests.ATraceParentFor(traceIdOfTheCall)
            );

            using var reply = await client.SendAsync(request);

            var recordOfTheCall = await channel.WaitForRecordAsync<RequestTelemetry>(sent =>
                sent.Context.Operation.Id == traceIdOfTheCall.ToHexString()
            );

            await Assert.That(recordOfTheCall?.Url?.AbsolutePath).IsEqualTo("/health/database");
        }

        // A connection string in the form Pellerex writes for an app, to the given server, with
        // the given time limit of its own.
        private static string AConnectionStringTo(
            string server,
            int connectionTimeLimitSeconds = PellerexConnectionTimeLimitSeconds
        )
        {
            return $"Server=tcp:{server};Initial Catalog={DatabaseName};Persist Security Info=False;User ID={UserName};Password={Password};MultipleActiveResultSets=True;Encrypt=True;TrustServerCertificate=False;Connection Timeout={connectionTimeLimitSeconds};";
        }

        // The app's connection string without the given part.
        private static string TheAppsConnectionStringWithout(string part)
        {
            var connectionString = new DbConnectionStringBuilder
            {
                ConnectionString = TheAppsConnectionString,
            };

            connectionString.Remove(part);

            return connectionString.ConnectionString;
        }

        // The address of the given listener, in the connection string's form.
        private static string AddressOf(TcpListener listener)
        {
            return $"{IPAddress.Loopback},{((IPEndPoint)listener.LocalEndpoint).Port}";
        }

        // An address on this computer where nothing listens: one a listener held and gave back.
        private static string AnAddressWhereNothingListens()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            var address = AddressOf(listener);

            listener.Stop();

            return address;
        }

        // The app the given factory starts, with the given connection string as its secret, over
        // any the computer's own secrets hold.
        private static WebApplicationFactory<Program> WithTheConnectionString(
            WebApplicationFactory<Program> factory,
            string connectionString
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration(
                    (_, configuration) =>
                        configuration.AddInMemoryCollection(
                            new Dictionary<string, string> { [SecretName] = connectionString }
                        )
                )
            );
        }

        // The app the given factory starts, with the stand-in driver in place of SQL Server's.
        private static WebApplicationFactory<Program> WithTheDriver(
            WebApplicationFactory<Program> factory,
            DatabaseDriverMock driver
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<DbProviderFactory>(driver)
                )
            );
        }

        // A logger of the test's own, which keeps lines at the levels the template's settings set,
        // in the given stand-in for where they go. The test disposes it.
        private static Logger TheTemplatesLogWritingTo(LogSinkMock lines)
        {
            var logLevels = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    Startup.BuildConfiguration().GetSection(LogLevelsSection).AsEnumerable()
                )
                .Build();

            return new LoggerConfiguration()
                .ReadFrom.Configuration(logLevels)
                .WriteTo.Sink(lines)
                .CreateLogger();
        }

        // The app the given factory starts, writing its lines with the given logger.
        private static WebApplicationFactory<Program> WithTheLog(
            WebApplicationFactory<Program> factory,
            Logger log
        )
        {
            return factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<ILoggerFactory>(new SerilogLoggerFactory(log))
                )
            );
        }

        // Each line the database check wrote, as its level, its text and, when it has one, the
        // exception it carries, so an exception with the driver's text attached would show.
        private static IReadOnlyList<string> TheChecksLines(LogSinkMock lines)
        {
            return lines
                .LinesWritten.Where(line => SourceOf(line) == SourceOfTheChecksLines)
                .Select(line => $"{line.Level}: {line.RenderMessage()} {line.Exception}".TrimEnd())
                .ToList();
        }

        // The class a line was written by, empty for a line that names none.
        private static string SourceOf(LogEvent line)
        {
            return line.Properties.TryGetValue(SourceLogProperty, out var source)
                ? ((ScalarValue)source).Value as string
                : string.Empty;
        }

        private static string PathOf(LogEvent requestLine)
        {
            return ((ScalarValue)requestLine.Properties[RequestPathLogProperty]).Value as string;
        }
    }
}
