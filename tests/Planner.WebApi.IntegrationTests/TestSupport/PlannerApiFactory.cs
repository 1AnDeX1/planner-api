using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog.Core;

namespace Planner.WebApi.IntegrationTests.TestSupport;

/// <summary>
/// Hosts the real WebApi pipeline plus <see cref="TestErrorsController"/>, which exists only in this test assembly
/// to exercise the Result-to-HTTP mapping and the exception handler. This variant has no database: it is for tests
/// of the pipeline itself. Use <see cref="DatabaseApiFactory"/> when a test needs PostgreSQL.
/// </summary>
public class PlannerApiFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "integration-test-signing-key-0123456789abcdef";
    public const string Issuer = "planner-api";
    public const string Audience = "planner-web";

    private readonly string _keysPath = Path.Combine(Path.GetTempPath(), "planner-api-tests-keys-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// The key ring of the application (Data Protection). It is the factory's own, in a temporary folder removed with it; an application
    /// that works on a copy of another one's database must have the keys of that one (it can read what was encrypted there), so it is
    /// given a copy of them here.
    /// </summary>
    public string DataProtectionKeysPath { get; init; } = string.Empty;

    /// <summary>The folder with the keys this factory writes when no <see cref="DataProtectionKeysPath"/> is given.</summary>
    public string OwnKeysPath => _keysPath;

    /// <summary>Everything the application logged, for tests that assert that secrets stay out of the logs.</summary>
    public CapturingLogSink Logs { get; } = new();

    /// <summary>The connection string; the default points at nothing, and migrations are off.</summary>
    protected virtual string ConnectionString => "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1;Command Timeout=1";

    /// <summary>The environment of the host; Production for the tests of the hardening checks.</summary>
    protected virtual string EnvironmentName => "Development";

    /// <summary>The address the test server reports for every request (it has none of its own); null leaves it unset.</summary>
    protected virtual string? RemoteAddress => null;

    /// <summary>Configuration on top of <see cref="BaseSettings"/>; later wins.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);

        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = ConnectionString,
            ["Database:MigrateOnStartup"] = "false",

            // Development turns the demo seed on (appsettings.Development.json); a test that does not ask for it must not get it.
            // Neither does a test host run a job server: the ones that need one say so.
            ["Seed:Demo"] = "false",
            ["Hangfire:ServerEnabled"] = "false",

            // Plenty of tests sign up and sign in from one address: the limits are off unless a test asks for them.
            ["RateLimiting:Enabled"] = "false",
            ["Auth:Jwt:SigningKey"] = SigningKey,
            ["Auth:AllowRegistration"] = "true",
            ["Auth:SecureCookies"] = "false",
            ["DataProtection:KeysPath"] = DataProtectionKeysPath.Length > 0 ? DataProtectionKeysPath : _keysPath,
        };
        foreach (var (key, value) in Overrides)
        {
            settings[key] = value;
        }

        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));

        builder.ConfigureTestServices(services =>
        {
            services.AddControllers().AddApplicationPart(typeof(TestErrorsController).Assembly);
            services.AddSingleton<ILogEventSink>(Logs);

            if (RemoteAddress is { } address)
            {
                services.AddTransient<IStartupFilter>(_ => new RemoteAddressStartupFilter(System.Net.IPAddress.Parse(address)));
            }
        });
    }

    /// <summary>
    /// Starting the host runs everything the application does at start (migrations when asked, the demo seed, the job server).
    /// It happens on the thread pool, outside any synchronization context of the test runner, and is bounded.
    /// </summary>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var start = Task.Run(() => base.CreateHost(builder));
        if (!start.Wait(HostStartTimeout))
        {
            throw new TimeoutException(
                $"The application did not start within {HostStartTimeout.TotalMinutes:0} minutes (migrations, demo seed or the job server at start). " +
                "If the database is a container: Docker does not respond.");
        }

        return start.GetAwaiter().GetResult();
    }

    public override async ValueTask DisposeAsync()
    {
        // Stopping the host runs HangfireServerHost.StopAsync, which disposes the job server synchronously (BackgroundJobServer.Dispose
        // waits for shutdown on the calling thread). Called directly, that block happens before Task.WhenAny is reached and the limit
        // below can never fire (stack of a hung run: BackgroundDispatcher.Wait under DisposeAsync); on the thread pool it can.
        var stop = Task.Run(() => base.DisposeAsync().AsTask());
        if (await Task.WhenAny(stop, Task.Delay(HostStopTimeout)) != stop)
        {
            throw new TimeoutException(
                $"The application did not stop within {HostStopTimeout.TotalMinutes:0} minutes (the job server or a request that does not end).");
        }

        await stop;
        GC.SuppressFinalize(this);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_keysPath))
        {
            Directory.Delete(_keysPath, recursive: true);
        }
    }

    private static readonly TimeSpan HostStartTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HostStopTimeout = TimeSpan.FromMinutes(2);
}

/// <summary>Sets the address of the connection before anything else runs: the test server has none, a proxy-aware pipeline needs one.</summary>
internal sealed class RemoteAddressStartupFilter : IStartupFilter
{
    private readonly System.Net.IPAddress _address;

    public RemoteAddressStartupFilter(System.Net.IPAddress address)
    {
        _address = address;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = _address;
            return nextMiddleware(context);
        });
        next(app);
    };
}

/// <summary>The application with its own, fully migrated database (needs Docker).</summary>
public class DatabaseApiFactory : PlannerApiFactory
{
    private readonly Lazy<string> _connectionString;

    public DatabaseApiFactory() : this(null)
    {
    }

    /// <param name="database">Where the database comes from when the host is built; by default a copy of the migrated template.</param>
    protected DatabaseApiFactory(Func<string>? database)
    {
        _connectionString = new(database ?? PostgresServer.CreateDatabase);
    }

    /// <summary>The connection string of the database of this application (created when first needed).</summary>
    public string DatabaseConnectionString => _connectionString.Value;

    protected override string ConnectionString => _connectionString.Value;
}

/// <summary>Registration is closed (the production default).</summary>
public sealed class RegistrationClosedApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Auth:AllowRegistration"] = "false" };
}

/// <summary>The refresh cookie carries the Secure flag (TLS-terminating proxy in front).</summary>
public sealed class SecureCookiesApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Auth:SecureCookies"] = "true" };
}

/// <summary>A database that has no schema; <c>Database:MigrateOnStartup</c> must create it.</summary>
public sealed class MigrateOnStartupApiFactory : PlannerApiFactory
{
    private readonly Lazy<string> _connectionString = new(PostgresServer.CreateBlankDatabase);

    public string BlankDatabaseConnectionString => _connectionString.Value;

    protected override string ConnectionString => _connectionString.Value;

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Database:MigrateOnStartup"] = "true" };
}
