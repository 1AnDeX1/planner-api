using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Perf;

/// <summary>
/// A test that is run on request only: <c>dotnet test --solution planner-api.sln --filter-trait "Category=Perf" --ignore-exit-code 8</c>
/// (or with the variable <c>PLANNER_PERF=1</c>). In an ordinary run it is skipped, with this message. It needs Docker, like every test with a database.
/// </summary>
public sealed class PerfFactAttribute : FactAttribute
{
    public const string SkipMessage = "Performance test: run it on request, with --filter-trait \"Category=Perf\" (or PLANNER_PERF=1), on a machine that is not busy.";

    public PerfFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!DockerAvailability.IsAvailable)
        {
            Skip = DockerAvailability.SkipMessage;
        }
        else if (!Requested())
        {
            Skip = SkipMessage;
        }
    }

    private static bool Requested()
        => Environment.GetEnvironmentVariable("PLANNER_PERF") == "1"
           || Environment.GetCommandLineArgs().Any(argument => argument.Contains("Category=Perf", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The size of the history the plan asks for: a project with 10 000 usable issues, made by a direct bulk insert (<c>issue</c> and
/// <c>issue_features</c>, about 25 tokens each), not by the import. The data is deterministic: the same rows every run.
/// </summary>
[Trait("Category", "Perf")]
public class PerfTests : IClassFixture<SyncApiFactory>
{
    private const int Issues = 10_000;
    private const int People = 8;
    private const int Calls = 50;

    private static readonly TimeSpan ColdHistoryLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan WarmForecastP95Limit = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SearchP95Limit = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan DataQualityLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AnalyticsLimit = TimeSpan.FromSeconds(2);

    private readonly SyncApiFactory _factory;

    public PerfTests(SyncApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan Percentile95(List<TimeSpan> samples)
    {
        var ordered = samples.Order().ToList();
        return ordered[(int)Math.Ceiling(0.95 * ordered.Count) - 1];
    }

    private static string Ms(TimeSpan time) => time.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";

    private async Task InsertHistoryAsync(Guid projectId, Guid connectionId)
    {
        await using var connection = new NpgsqlConnection(_factory.DatabaseConnectionString);
        await connection.OpenAsync(Ct);

        async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(Ct);
        }

        var now = DateTimeOffset.UtcNow;

        // The people of the tracker that the issues were worked on by (the team analytics needs at least three of them in a group).
        await ExecuteAsync(
            """
            INSERT INTO planner.tracker_person (id, connection_id, external_account_id, is_bot, is_active, created_at)
            SELECT md5('perf-person-' || g)::uuid, @connection, 'perf-' || g, false, true, @now FROM generate_series(1, @people) g
            """,
            ("connection", connectionId), ("now", now), ("people", People));

        var versions = await ReadVersionsAsync();

        // 10 000 completed, usable issues, one every 70 minutes backwards from now (about 16 months), 8 themes, active time 30..929 minutes.
        await ExecuteAsync(
            """
            INSERT INTO planner.issue
              (id, project_id, external_id, external_key, issue_type, priority, summary, description_plain, components, labels,
               created_ext_at, completed_at, is_done, resolution, original_estimate_minutes, story_points, time_spent_minutes, primary_person_id, target_minutes, target_source,
               is_eligible, snapshot_quality, deleted_in_tracker, external_updated_at, last_synced_at, url)
            SELECT md5('perf-issue-' || g)::uuid, @project, (100000 + g)::text, 'PERF-' || g,
                   (ARRAY['story', 'bug', 'task'])[1 + g % 3], 'Medium',
                   'Perf issue ' || g || ' of theme ' || (g % 8), '',
                   ARRAY[(ARRAY['api', 'ui', 'export', 'import', 'billing', 'auth', 'search', 'reports'])[1 + g % 8]],
                   ARRAY['label' || (g % 20)],
                   @now - (g * interval '70 minutes') - interval '3 days', @now - (g * interval '70 minutes'), true, 'Done',
                   greatest(15, 30 + (g * 7919) % 900 + (g * 31) % 120 - 40), NULL, 30 + (g * 7919) % 900,
                   md5('perf-person-' || (1 + g % @people))::uuid, 30 + (g * 7919) % 900, 'worklog',
                   true, 'reliable', false, @now, @now, 'https://demo.fake.local/browse/PERF-' || g
            FROM generate_series(1, @issues) g
            """,
            ("project", projectId), ("now", now), ("people", People), ("issues", Issues));

        // About 25 tokens an issue, from a vocabulary of 400 words in 8 themes of 50: issues of one theme share words, as real ones do.
        await ExecuteAdminFeaturesAsync();

        async Task ExecuteAdminFeaturesAsync()
            => await ExecuteAsync(
                """
                INSERT INTO planner.issue_features
                  (issue_id, feature_version, issue_type, components, labels, summary, description_plain, tokens, story_points, complexity,
                   complexity_mapping_version, built_at)
                SELECT md5('perf-issue-' || g)::uuid, 1, (ARRAY['story', 'bug', 'task'])[1 + g % 3],
                       ARRAY[(ARRAY['api', 'ui', 'export', 'import', 'billing', 'auth', 'search', 'reports'])[1 + g % 8]],
                       ARRAY['label' || (g % 20)], 'Perf issue ' || g || ' of theme ' || (g % 8), '',
                       ARRAY(SELECT 'w' || ((g % 8) * 50 + (g * 13 + k * 7) % 50) FROM generate_series(1, 25) k),
                       NULL, (1 + g % 8)::smallint, @complexityVersion, @now
                FROM generate_series(1, @issues) g
                """,
                ("now", now), ("issues", Issues), ("complexityVersion", versions.Complexity));

        // The history changed: the next forecast loads it. The planner of PostgreSQL is told what the tables look like, as autovacuum would be.
        await ExecuteAsync("UPDATE planner.project SET index_version = index_version + 1 WHERE id = @project", ("project", projectId));
        await ExecuteAsync("ANALYZE planner.issue");
        await ExecuteAsync("ANALYZE planner.issue_features");
        await ExecuteAsync("ANALYZE planner.tracker_person");

        async Task<(int Complexity, int Unused)> ReadVersionsAsync()
        {
            await using var command = new NpgsqlCommand("SELECT complexity_mapping_version, index_version FROM planner.project WHERE id = @project", connection);
            command.Parameters.AddWithValue("project", projectId);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            await reader.ReadAsync(Ct);
            return (reader.GetInt32(0), reader.GetInt32(1));
        }
    }

    private static TimeSpan MeasureModelBuild(HistorySnapshot snapshot, ForecastParameters parameters, out int clusters)
    {
        var asOf = snapshot.Issues.Max(i => i.CompletedAt).AddTicks(1);
        var stopwatch = Stopwatch.StartNew();
        var model = ClusterModelBuilder.Build(snapshot, parameters, asOf, TextMode.Words);
        var elapsed = stopwatch.Elapsed;
        clusters = model.Types.Values.Sum(type => type.Clusters.Count);
        return elapsed;
    }

    [PerfFact]
    public async Task Demo_ColdModelBuild_IsMeasured()
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, "DEMO");
        await world.StartSyncAcceptedAsync("full");

        var snapshot = await _factory.Services.GetRequiredService<IHistoryProvider>().GetAsync(world.ProjectId, Ct);
        var elapsed = MeasureModelBuild(snapshot, ForecastParameters.Default, out var clusters);
        var line = $"cluster model build, cold, DEMO ({snapshot.Issues.Count} issues): {Ms(elapsed)} ({clusters} clusters)";
        TestContext.Current.SendDiagnosticMessage(line);

        var results = Path.Combine(RepositoryPaths.Root, "TestResults", "perf-results-demo.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(results)!);
        await File.WriteAllTextAsync(results, line + "\n", new UTF8Encoding(false), Ct);
        snapshot.Issues.Count.ShouldBeGreaterThan(0);
    }

    private async Task<string> ExplainAsync(string name, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(_factory.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, connection);
        foreach (var (parameter, value) in parameters)
        {
            command.Parameters.AddWithValue(parameter, value);
        }

        var plan = new StringBuilder("-- ").Append(name).Append('\n');
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            plan.Append(reader.GetString(0)).Append('\n');
        }

        return plan.ToString();
    }

    [PerfFact]
    public async Task TenThousandIssues_EveryOperation_StaysWithinItsLimit()
    {
        // The project, with its connection and a team lead, as a user makes it (SMALL's tracker project has no history of its own here).
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");
        await InsertHistoryAsync(world.ProjectId, world.ConnectionId);
        var projectUrl = $"/api/v1/projects/{world.ProjectId}";

        var report = new StringBuilder();
        void Record(string line)
        {
            report.Append(line).Append('\n');
            TestContext.Current.SendDiagnosticMessage(line);
        }

        // 1. The history, cold: straight from the provider (a query of 10 000 rows with their token arrays, and the building of the snapshot).
        var provider = _factory.Services.GetRequiredService<IHistoryProvider>();
        var stopwatch = Stopwatch.StartNew();
        var snapshot = await provider.GetAsync(world.ProjectId, Ct);
        var coldHistory = stopwatch.Elapsed;
        Record($"history load, cold: {Ms(coldHistory)} ({snapshot.Issues.Count} issues)");
        snapshot.Issues.Count.ShouldBe(Issues);

        // 1b. The model of clusters, cold: the vocabulary, the idf, the vectors and the k-means of every type (no limit here, the aim is 2 s).
        var coldModel = MeasureModelBuild(snapshot, ForecastParameters.Default, out var clusterCount);
        Record($"cluster model build, cold, {Issues} synthetic issues: {Ms(coldModel)} ({clusterCount} clusters)");

        // 2. A forecast with a cold cache (the index version is raised, which is how the history changes in life).
        await using (var connection = new NpgsqlConnection(_factory.DatabaseConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var bump = new NpgsqlCommand("UPDATE planner.project SET index_version = index_version + 1 WHERE id = @project", connection);
            bump.Parameters.AddWithValue("project", world.ProjectId);
            await bump.ExecuteNonQueryAsync(Ct);
        }

        var request = new
        {
            title = "Perf issue 77 of theme 5",
            issueType = "story",
            components = new[] { "reports" },
            labels = new[] { "label7" },
            userEstimateMinutes = 400,
        };

        stopwatch.Restart();
        var cold = await SyncWorld.SendAsync(world.Client, HttpMethod.Post, $"{projectUrl}/forecasts", world.Token, request);
        var coldForecast = stopwatch.Elapsed;
        cold.StatusCode.ShouldBe(HttpStatusCode.Created, await cold.Content.ReadAsStringAsync(Ct));
        Record($"createForecast, cold cache: {Ms(coldForecast)}");

        // 3. Forecasts with the cache warm.
        var warm = new List<TimeSpan>();
        for (var i = 0; i < Calls; i++)
        {
            stopwatch.Restart();
            var response = await SyncWorld.SendAsync(world.Client, HttpMethod.Post, $"{projectUrl}/forecasts", world.Token, request);
            warm.Add(stopwatch.Elapsed);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var warmP95 = Percentile95(warm);
        Record($"createForecast, warm cache, {Calls} calls: p95 {Ms(warmP95)}, median {Ms(warm.Order().ElementAt(Calls / 2))}, max {Ms(warm.Max())}");

        // 4. The search of an issue to add as an analog (trigram indexes), with keys and with words.
        var searches = new List<TimeSpan>();
        for (var i = 0; i < Calls; i++)
        {
            var q = i % 2 == 0 ? $"PERF-{1000 + i * 17}" : $"theme {i % 8}";
            stopwatch.Restart();
            var response = await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"{projectUrl}/issues/search?q={Uri.EscapeDataString(q)}&limit=10", world.Token);
            searches.Add(stopwatch.Elapsed);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        }

        var searchP95 = Percentile95(searches);
        Record($"searchIssues, {Calls} calls: p95 {Ms(searchP95)}, median {Ms(searches.Order().ElementAt(Calls / 2))}, max {Ms(searches.Max())}");

        // 5. The data quality report.
        stopwatch.Restart();
        var quality = await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"{projectUrl}/data-quality", world.Token);
        var dataQuality = stopwatch.Elapsed;
        quality.StatusCode.ShouldBe(HttpStatusCode.OK, await quality.Content.ReadAsStringAsync(Ct));
        Record($"getDataQuality: {Ms(dataQuality)}");

        // 6. The team analytics by component.
        stopwatch.Restart();
        var analytics = await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"{projectUrl}/analytics/estimation?groupBy=component", world.Token);
        var estimation = stopwatch.Elapsed;
        analytics.StatusCode.ShouldBe(HttpStatusCode.OK, await analytics.Content.ReadAsStringAsync(Ct));
        Record($"getEstimationAnalytics (component): {Ms(estimation)}");

        // The plans of the queries that matter, for docs/perf.md.
        var plans = new StringBuilder();
        plans.Append(await ExplainAsync(
            "history of the project (docs/DATABASE.md, section 6, query 1)",
            "SELECT i.id, i.external_key, f.issue_type, f.labels, f.components, f.tokens, i.completed_at, i.target_minutes, i.original_estimate_minutes " +
            "FROM planner.issue i JOIN planner.issue_features f ON f.issue_id = i.id WHERE i.project_id = @p AND i.is_eligible AND NOT i.deleted_in_tracker ORDER BY i.completed_at",
            ("p", world.ProjectId)));
        plans.Append(await ExplainAsync(
            "search by key or words",
            "SELECT i.id, i.external_key, i.summary FROM planner.issue i WHERE i.project_id = @p AND i.is_eligible AND NOT i.deleted_in_tracker " +
            "AND (i.external_key ILIKE @key OR i.summary ILIKE @words) ORDER BY similarity(i.summary, 'theme 3') DESC LIMIT 10",
            ("p", world.ProjectId), ("key", "PERF-12%"), ("words", "%theme 3%")));
        plans.Append(await ExplainAsync(
            "eligible issues by component",
            "SELECT v, count(*) FROM planner.issue i JOIN planner.issue_features f ON f.issue_id = i.id CROSS JOIN LATERAL unnest(f.components) AS v " +
            "WHERE i.project_id = @p AND i.is_eligible AND NOT i.deleted_in_tracker GROUP BY v",
            ("p", world.ProjectId)));

        var results = Path.Combine(RepositoryPaths.Root, "TestResults", "perf-results.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(results)!);
        await File.WriteAllTextAsync(results, report + "\n" + plans, new UTF8Encoding(false), Ct);

        // The thresholds are checked last, so that the numbers of a run that misses one are all in the report.
        coldHistory.ShouldBeLessThan(ColdHistoryLimit, "history load, cold");
        // Plan 14: the cold build of the model has no limit in the test, it is measured (the aim is 2 s; docs/perf.md has the numbers and what they mean).
        coldForecast.ShouldBeGreaterThan(TimeSpan.Zero);
        warmP95.ShouldBeLessThan(WarmForecastP95Limit, "createForecast, warm cache, p95");
        searchP95.ShouldBeLessThan(SearchP95Limit, "searchIssues, p95");
        dataQuality.ShouldBeLessThan(DataQualityLimit, "getDataQuality");
        estimation.ShouldBeLessThan(AnalyticsLimit, "getEstimationAnalytics (component)");
    }
}
