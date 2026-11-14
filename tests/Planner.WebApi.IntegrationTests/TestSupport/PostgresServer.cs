using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Planner.WebApi.IntegrationTests.TestSupport;

/// <summary>Detects a local Docker engine so that database-backed tests are skipped, with a message, instead of failing.</summary>
public static class DockerAvailability
{
    public const string SkipMessage = "Docker is not available: start Docker Desktop (or set DOCKER_HOST) to run database tests.";

    public static bool IsAvailable { get; } = Detect();

    private static bool Detect()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            string[] pipes = ["dockerDesktopLinuxEngine", "docker_engine"];
            return pipes.Any(pipe => File.Exists($@"\\.\pipe\{pipe}"));
        }

        return File.Exists("/var/run/docker.sock");
    }
}

/// <summary>A fact that is skipped when Docker is missing.</summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!DockerAvailability.IsAvailable)
        {
            Skip = DockerAvailability.SkipMessage;
        }
    }
}

/// <summary>A theory that is skipped when Docker is missing.</summary>
public sealed class DockerTheoryAttribute : TheoryAttribute
{
    public DockerTheoryAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!DockerAvailability.IsAvailable)
        {
            Skip = DockerAvailability.SkipMessage;
        }
    }
}

/// <summary>
/// One PostgreSQL container for the whole test run, started on first use (the Ryuk reaper removes it when the run ends).
/// Every test class gets its own database, copied from a migrated template.
/// </summary>
public static class PostgresServer
{
    private const string TemplateDatabase = "planner_template";

    /// <summary>The longest the container may take to start, and (separately) the migrations of the template database.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The longest a test class waits for a database of its own. It covers a wait behind another class that is starting the container
    /// (so it is longer than the two limits above together) and is the last line: a limit that fires here means something else blocked.
    /// </summary>
    public static readonly TimeSpan DatabaseTimeout = TimeSpan.FromMinutes(5);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PostgreSqlContainer? _container;

    /// <summary>A new database with all migrations applied.</summary>
    public static async Task<string> CreateDatabaseAsync()
    {
        await EnsureStartedAsync();
        var name = "t_" + Guid.NewGuid().ToString("N");
        await ExecuteAdminAsync($"CREATE DATABASE {name} TEMPLATE {TemplateDatabase}");
        return ConnectionStringFor(name);
    }

    /// <summary>
    /// A copy of a database a test has prepared (migrated and filled, for example with an imported project), made with
    /// <c>CREATE DATABASE … TEMPLATE …</c>: a copy of files, far cheaper than redoing the work. The source must not be in use: its
    /// application has to be stopped first, and any session still open on it is ended here.
    /// </summary>
    public static async Task<string> CloneDatabaseAsync(string templateConnectionString)
    {
        await EnsureStartedAsync();
        var template = new NpgsqlConnectionStringBuilder(templateConnectionString).Database
                       ?? throw new ArgumentException("The connection string names no database.", nameof(templateConnectionString));
        var name = "t_" + Guid.NewGuid().ToString("N");

        await ExecuteAdminAsync(
            $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{template}' AND pid <> pg_backend_pid()");
        await ExecuteAdminAsync($"CREATE DATABASE {name} TEMPLATE {template}");
        return ConnectionStringFor(name);
    }

    /// <summary>The blocking form of <see cref="CloneDatabaseAsync"/>, bounded like <see cref="CreateDatabase"/>.</summary>
    public static string CloneDatabase(string templateConnectionString)
        => Wait(Task.Run(() => CloneDatabaseAsync(templateConnectionString)), "a copy of a prepared test database");

    /// <summary>Drops a database with everybody connected to it (the way to make a running application's database vanish).</summary>
    public static async Task DropDatabaseAsync(string connectionString)
    {
        var name = new NpgsqlConnectionStringBuilder(connectionString).Database
                   ?? throw new ArgumentException("The connection string names no database.", nameof(connectionString));
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
    }

    /// <summary>A new, empty database (no schema at all).</summary>
    public static async Task<string> CreateBlankDatabaseAsync()
    {
        await EnsureStartedAsync();
        var name = "b_" + Guid.NewGuid().ToString("N");
        await ExecuteAdminAsync($"CREATE DATABASE {name}");
        return ConnectionStringFor(name);
    }

    /// <summary>
    /// <see cref="CreateDatabaseAsync"/> for code that cannot be asynchronous (a factory reads its connection string while it is being
    /// configured). The work runs on the thread pool, outside any synchronization context of the test runner, and the wait is bounded.
    /// </summary>
    public static string CreateDatabase() => Wait(Task.Run(CreateDatabaseAsync), "a test database");

    /// <summary>The blocking form of <see cref="CreateBlankDatabaseAsync"/>, bounded like <see cref="CreateDatabase"/>.</summary>
    public static string CreateBlankDatabase() => Wait(Task.Run(CreateBlankDatabaseAsync), "a blank test database");

    private static string Wait(Task<string> work, string what)
    {
        if (!work.Wait(DatabaseTimeout))
        {
            throw new TimeoutException(
                $"Getting {what} took more than {DatabaseTimeout.TotalMinutes:0} minutes: the PostgreSQL test container is not answering " +
                "(Docker does not respond) or another test class holds the start of the container. Check Docker Desktop.");
        }

        return work.GetAwaiter().GetResult();
    }

    private static async Task EnsureStartedAsync()
    {
        if (_container is not null)
        {
            return;
        }

        if (!await Gate.WaitAsync(DatabaseTimeout))
        {
            throw new TimeoutException(
                $"Waited more than {DatabaseTimeout.TotalMinutes:0} minutes for the PostgreSQL test container to be started by another test class: Docker does not respond.");
        }

        try
        {
            if (_container is not null)
            {
                return;
            }

            var container = new PostgreSqlBuilder("postgres:16")
                .WithDatabase("planner_tests")
                .WithUsername("planner")
                .WithPassword("planner_tests")
                .Build();

            using (var start = new CancellationTokenSource(StartTimeout))
            {
                try
                {
                    await container.StartAsync(start.Token);
                }
                catch (OperationCanceledException) when (start.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Docker does not respond: the PostgreSQL test container did not start within {StartTimeout.TotalMinutes:0} minutes. " +
                        "Check that Docker Desktop is running and can pull postgres:16.");
                }
            }

            _container = container;

            using (var migrate = new CancellationTokenSource(StartTimeout))
            {
                try
                {
                    await ExecuteAdminAsync($"CREATE DATABASE {TemplateDatabase}", migrate.Token);
                    var options = new DbContextOptionsBuilder<AppDbContext>().Configure(ConnectionStringFor(TemplateDatabase)).Options;
                    await using var context = new AppDbContext(options);
                    await context.Database.MigrateAsync(migrate.Token);
                }
                catch (OperationCanceledException) when (migrate.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"The migrations of the template database did not finish within {StartTimeout.TotalMinutes:0} minutes: the PostgreSQL test container does not answer.");
                }
            }

            NpgsqlConnection.ClearAllPools();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string ConnectionStringFor(string database)
        => new NpgsqlConnectionStringBuilder(_container!.GetConnectionString()) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(string sql, CancellationToken ct = default)
    {
        var admin = new NpgsqlConnectionStringBuilder(_container!.GetConnectionString()) { Database = "postgres", Pooling = false, Timeout = 30 };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 60 };
        await command.ExecuteNonQueryAsync(ct);
    }
}
