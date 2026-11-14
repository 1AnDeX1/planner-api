using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container per test run, shared by all tests of the <see cref="PostgresCollectionDefinition"/>.
/// All migrations are applied once to a template database; every test then gets its own copy
/// (<see cref="CreateDatabaseAsync"/>), so tests are isolated and fast. Tests that need a database use
/// <see cref="DockerFactAttribute"/> so they are skipped, not failed, when Docker is missing; the container is then never built.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private const string TemplateDatabase = "planner_template";

    /// <summary>The longest the container may take to start, and (separately) the migrations of the template database. Same limits as in the WebApi tests.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The longest a test waits for a database of its own, and the longest the container may take to stop.</summary>
    public static readonly TimeSpan DatabaseTimeout = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(2);

    private PostgreSqlContainer? _container;

    public string ConnectionString => Container.GetConnectionString();

    private PostgreSqlContainer Container
        => _container ?? throw new InvalidOperationException(DockerAvailability.SkipMessage);

    public async ValueTask InitializeAsync()
    {
        if (!DockerAvailability.IsAvailable)
        {
            return;
        }

        // Build() contacts the Docker endpoint, so it must not run when Docker is missing.
        _container = new PostgreSqlBuilder("postgres:16")
            .WithDatabase("planner_tests")
            .WithUsername("planner")
            .WithPassword("planner_tests")
            .Build();

        using (var start = new CancellationTokenSource(StartTimeout))
        {
            try
            {
                await _container.StartAsync(start.Token);
            }
            catch (OperationCanceledException) when (start.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Docker does not respond: the PostgreSQL test container did not start within {StartTimeout.TotalMinutes:0} minutes. " +
                    "Check that Docker Desktop is running and can pull postgres:16.");
            }
        }

        using (var migrate = new CancellationTokenSource(StartTimeout))
        {
            try
            {
                await ExecuteAdminAsync($"CREATE DATABASE {TemplateDatabase}", migrate.Token);
                await using var context = CreateContext(ConnectionStringFor(TemplateDatabase));
                await context.Database.MigrateAsync(migrate.Token);
            }
            catch (OperationCanceledException) when (migrate.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The migrations of the template database did not finish within {StartTimeout.TotalMinutes:0} minutes: the PostgreSQL test container does not answer.");
            }
        }

        // A template database must have no open connections when it is copied.
        NpgsqlConnection.ClearAllPools();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            var stop = _container.DisposeAsync().AsTask();
            if (await Task.WhenAny(stop, Task.Delay(StopTimeout)) != stop)
            {
                throw new TimeoutException($"The PostgreSQL test container did not stop within {StopTimeout.TotalMinutes:0} minutes: Docker does not respond.");
            }

            await stop;
        }
    }

    /// <summary>A new database with all migrations applied; returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(DatabaseTimeout);
        try
        {
            await ExecuteAdminAsync($"CREATE DATABASE {name} TEMPLATE {TemplateDatabase}", timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Getting a test database took more than {DatabaseTimeout.TotalMinutes:0} minutes: the PostgreSQL test container is not answering (Docker does not respond).");
        }

        return ConnectionStringFor(name);
    }

    public static AppDbContext CreateContext(string connectionString)
        => new(new DbContextOptionsBuilder<AppDbContext>().Configure(connectionString).Options);

    /// <summary>Runs a SQL script inside the container (psql) and returns its exit code.</summary>
    public async Task<long> ExecuteScriptAsync(string sql, CancellationToken ct)
    {
        var result = await Container.ExecScriptAsync(sql, ct);
        return result.ExitCode ?? -1L;
    }

    private string ConnectionStringFor(string database)
        => new NpgsqlConnectionStringBuilder(Container.GetConnectionString()) { Database = database, Pooling = true }.ConnectionString;

    private async Task ExecuteAdminAsync(string sql, CancellationToken ct = default)
    {
        // Connection and command have limits of their own, so that a server that does not answer cannot hold a test for ever.
        var admin = new NpgsqlConnectionStringBuilder(Container.GetConnectionString()) { Database = "postgres", Pooling = false, Timeout = 30 };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 60 };
        await command.ExecuteNonQueryAsync(ct);
    }
}
