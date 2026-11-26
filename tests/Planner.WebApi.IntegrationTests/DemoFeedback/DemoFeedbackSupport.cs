using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Features.Analytics;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Feedback;
using Planner.WebApi.IntegrationTests.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Planner.WebApi.IntegrationTests.DemoFeedback;

/// <summary>
/// The application started like the compose stack: the demo seed (<c>Seed:Demo</c>) and, when asked, the demo feedback seed (plan 12).
/// The clock is the application's own (the demo clock when the feedback seed is on): tests that need another "today" call the use cases
/// with a clock of their own.
/// </summary>
public sealed class DemoFeedbackApiFactory : SyncApiFactory
{
    /// <summary>A value for tests only; the real demo password comes from the environment.</summary>
    public const string Password = SeededApiFactory.Password;

    private readonly IReadOnlyDictionary<string, string?> _flags;

    internal DemoFeedbackApiFactory(Func<string>? database, IReadOnlyDictionary<string, string?> flags) : base(database)
    {
        _flags = flags;
    }

    protected override IReadOnlyDictionary<string, string?> ExtraSettings
    {
        get
        {
            var settings = new Dictionary<string, string?>
            {
                ["Seed:Demo"] = "true",
                ["Seed:Password"] = Password,
            };
            foreach (var (key, value) in _flags)
            {
                settings[key] = value;
            }

            return settings;
        }
    }
}

/// <summary>A forecast row as the table holds it (read by SQL of the test, not by the code under test).</summary>
internal sealed class PredictionRow
{
    public Guid Id { get; set; }

    public Guid Author { get; set; }

    public string Status { get; set; } = string.Empty;

    public DateTimeOffset AsOf { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public int? P15 { get; set; }

    public int? P50 { get; set; }

    public int? P85 { get; set; }

    public int? Actual { get; set; }

    public string? LinkedKey { get; set; }

    public Guid? LinkedIssueId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Month => CreatedAt.UtcDateTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class SeedCheckRow
{
    public Guid Id { get; set; }

    public DateTimeOffset AsOf { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset IssueCreatedAt { get; set; }

    public DateTimeOffset IssueCompletedAt { get; set; }

    public Guid IssueId { get; set; }

    public Guid? LinkedIssueId { get; set; }

    public int? Actual { get; set; }

    public int IssueActive { get; set; }

    public bool OwnAnalog { get; set; }
}

internal sealed class EstimateRow
{
    public int Actual { get; set; }

    public int Estimate { get; set; }
}

internal static class DemoFeedbackSql
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<List<PredictionRow>> PredictionsAsync(this SyncApiFactory factory, Guid projectId)
        => factory.QueryAsync(db => db.Database.SqlQuery<PredictionRow>(
                $"""
                 SELECT id AS id, created_by_user_id AS author, status AS status, as_of AS as_of, created_at AS created_at,
                        p15_minutes AS p15, p50_minutes AS p50, p85_minutes AS p85, actual_effort_minutes AS actual,
                        linked_external_key AS linked_key, linked_issue_id AS linked_issue_id, title AS title
                 FROM planner.prediction WHERE project_id = {projectId} ORDER BY created_at, id
                 """)
            .ToListAsync(Ct));

    /// <summary>The rows of a table of the database (the name is one of the tests' own constants).</summary>
    public static async Task<int> CountAsync(this SyncApiFactory factory, string table)
    {
        var sql = "SELECT count(*)::int AS \"Value\" FROM " + table;
        return (await factory.QueryAsync(db => db.Database.SqlQueryRaw<int>(sql).ToListAsync(Ct))).Single();
    }

    /// <summary>The counts the idempotency of the seed is judged by.</summary>
    public static async Task<(int Predictions, int Analogs, int Audit, int Users, int Members)> CountsAsync(this SyncApiFactory factory)
        => (
            await factory.CountAsync("planner.prediction"),
            await factory.CountAsync("planner.prediction_analog"),
            await factory.CountAsync("planner.audit_log"),
            await factory.CountAsync("identity.asp_net_users"),
            await factory.CountAsync("planner.project_member"));

    public static Task ExecuteAsync(string connectionString, string sql)
        => ExecuteCoreAsync(connectionString, sql);

    private static async Task ExecuteCoreAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}

/// <summary>
/// DEMO and SMALL imported <b>once</b> by the demo seed into a database that then serves as a template (a copy for every scenario, like
/// <see cref="FeedbackFixture"/>), and one application that has the feedback seed as well. The connection of the demo project is encrypted
/// with the keys of the application that made it: the copies get a copy of its key ring.
/// </summary>
public sealed class DemoFeedbackFixture : IAsyncLifetime
{
    private static readonly IReadOnlyDictionary<string, string?> NoFlags = new Dictionary<string, string?>();

    private string _template = string.Empty;
    private string _keysPath = string.Empty;

    /// <summary>The application with <c>Seed:DemoFeedback=true</c>, started once for the scenarios that only read.</summary>
    internal DemoFeedbackApiFactory Seeded { get; private set; } = null!;

    /// <summary>How long the first start took with the demo seed alone (a new database, the migrations, the import of DEMO and SMALL), for comparison.</summary>
    public TimeSpan ImportStart { get; private set; }

    /// <summary>How long the whole start of <see cref="Seeded"/> took (the import is already in the template: this is the feedback seed and the host).</summary>
    public TimeSpan SeededStart { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var plain = new DemoFeedbackApiFactory(null, NoFlags);
        try
        {
            var importing = System.Diagnostics.Stopwatch.StartNew();
            _ = plain.CreateClient();
            ImportStart = importing.Elapsed;
            _template = plain.DatabaseConnectionString;

            // These tests describe the seed for groups of three people (the default before plan 14, now 5); a test that wants another size sets it itself.
            await DemoFeedbackSql.ExecuteAsync(_template, "UPDATE planner.project SET forecast_parameters = jsonb_set(forecast_parameters, '{kMinGroup}', '3') WHERE external_key = 'DEMO'");

            _keysPath = Path.Combine(Path.GetTempPath(), "planner-api-tests-keys-shared-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_keysPath);
            foreach (var file in Directory.EnumerateFiles(plain.OwnKeysPath))
            {
                File.Copy(file, Path.Combine(_keysPath, Path.GetFileName(file)));
            }
        }
        finally
        {
            // A database can be copied only when nobody is connected to it.
            await plain.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        Seeded = Start(new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" });
        _ = Seeded.CreateClient();
        SeededStart = started.Elapsed;
    }

    public async ValueTask DisposeAsync()
    {
        if (Seeded is not null)
        {
            await Seeded.DisposeAsync();
        }

        if (_keysPath.Length > 0 && Directory.Exists(_keysPath))
        {
            Directory.Delete(_keysPath, recursive: true);
        }
    }

    /// <summary>
    /// An application on a copy of the template (or of <paramref name="from"/>, the database of an application that has been stopped), with
    /// the flags given. It starts when it is first used (<c>CreateClient</c> or <c>Services</c>); the feedback seed runs then.
    /// </summary>
    internal DemoFeedbackApiFactory Start(IReadOnlyDictionary<string, string?>? flags = null, string? from = null)
    {
        var source = from ?? _template;
        return new DemoFeedbackApiFactory(() => PostgresServer.CloneDatabase(source), flags ?? NoFlags) { DataProtectionKeysPath = _keysPath };
    }

    /// <summary>The same, on a copy of the template that <paramref name="prepare"/> has changed before the application starts.</summary>
    internal DemoFeedbackApiFactory StartPrepared(IReadOnlyDictionary<string, string?> flags, Func<string, Task> prepare)
        => new DemoFeedbackApiFactory(
            () =>
            {
                var database = PostgresServer.CloneDatabase(_template);
                Task.Run(() => prepare(database)).GetAwaiter().GetResult();
                return database;
            },
            flags) { DataProtectionKeysPath = _keysPath };

    /// <summary>Stops an application and returns its database for copying.</summary>
    internal static async Task<string> StopAsync(DemoFeedbackApiFactory factory)
    {
        var database = factory.DatabaseConnectionString;
        await factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        return database;
    }
}

[CollectionDefinition(Name)]
public sealed class DemoFeedbackTestGroup : ICollectionFixture<DemoFeedbackFixture>
{
    public const string Name = "demo-feedback";
}

/// <summary>What a signed-in demo user of an application needs: a client, the token and the ids of the two projects.</summary>
internal sealed record DemoSession(HttpClient Client, string Token, Guid UserId, Guid DemoId, Guid SmallId)
{
    public static async Task<DemoSession> SignInAsync(DemoFeedbackApiFactory factory, string email = "lead@demo.local", string? password = null)
    {
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = password ?? DemoFeedbackApiFactory.Password }, TestContext.Current.CancellationToken);
        var body = await login.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        var token = json.RootElement.GetProperty("accessToken").GetString()!;
        var userId = json.RootElement.GetProperty("user").GetProperty("id").GetGuid();

        using var projects = await (await client.GetAsync("/api/v1/projects", token)).ExpectAsync(HttpStatusCode.OK);
        var byKey = projects.RootElement.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("externalKey").GetString()!, item => item.GetProperty("id").GetGuid());
        return new DemoSession(client, token, userId, byKey["DEMO"], byKey["SMALL"]);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
        => SyncWorld.SendAsync(Client, method, url, Token, body);

    public async Task<JsonDocument> GetAsync(string url, HttpStatusCode expected = HttpStatusCode.OK)
        => await (await Client.GetAsync(url, Token)).ExpectAsync(expected);

    public async Task<string> GetBodyAsync(string url)
    {
        var response = await Client.GetAsync(url, Token);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return body;
    }
}

/// <summary>The page "can I trust it" as the use case answers on a given day (the application's own clock cannot be moved after the seed).</summary>
internal static class TrustAtDay
{
    public static async Task<TrustDto> AskAsync(SyncApiFactory factory, Guid projectId, Guid leadId, DateTimeOffset today, int months)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(leadId);

        var clock = new SettableTimeProvider();
        clock.Set(today);
        var handler = new GetTrustHandler(
            sp.GetRequiredService<IProjectAccess>(),
            sp.GetRequiredService<IProjectQueries>(),
            sp.GetRequiredService<IAccuracyQueries>(),
            clock,
            sp.GetRequiredService<Planner.Application.Abstractions.Forecasting.IHistoryProvider>(),
            sp.GetRequiredService<Planner.Application.Features.Analytics.HistoricalCoverageCalculator>());

        var answer = await handler.HandleAsync(new GetTrustQuery(projectId, months), TestContext.Current.CancellationToken);
        answer.IsSuccess.ShouldBeTrue(answer.Error?.Code);
        return answer.Value;
    }
}

/// <summary>What the page must say, worked out from the rows of the table (independent of the code that makes the page).</summary>
internal sealed record ExpectedMonth(string Month, int Forecasts, int Authors, int Within, double MedianRatio)
{
    public static List<ExpectedMonth> From(IEnumerable<PredictionRow> rows, DateTimeOffset from, DateTimeOffset to)
        => [.. rows
            .Where(row => row.Status == "ok" && row.Actual is not null && row.CreatedAt >= from && row.CreatedAt <= to)
            .GroupBy(row => row.Month)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new ExpectedMonth(
                group.Key,
                group.Count(),
                group.Select(row => row.Author).Distinct().Count(),
                group.Count(row => row.P15 <= row.Actual && row.Actual <= row.P85),
                FeedbackJson.Median(group.Select(row => (double)row.Actual!.Value / row.P50!.Value))))];
}
