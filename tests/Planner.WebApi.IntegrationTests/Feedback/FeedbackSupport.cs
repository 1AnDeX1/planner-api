using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>
/// The tests of plan 10. DEMO is imported <b>once</b> (roles confirmed, a team lead), into a database that then serves as a template.
/// Every scenario gets a copy of it (<c>CREATE DATABASE … TEMPLATE …</c>) under an application of its own, because the scenarios
/// change forecasts, links, the clock and even the tracker's data: what one does is never seen by the next. <see cref="Factory"/> is the
/// application of the scenario that is running (the scenarios of a collection run one after another).
/// </summary>
public sealed class FeedbackFixture : IAsyncLifetime
{
    private ForecastApiFactory? _current;
    private string _template = string.Empty;
    private string _keysPath = string.Empty;
    private Registered _lead = null!;
    private Guid _connectionId;
    private Guid _projectId;

    /// <summary>The application of the current scenario: valid after <see cref="NewWorldAsync"/>.</summary>
    internal ForecastApiFactory Factory => _current ?? throw new InvalidOperationException("Call NewWorldAsync first: the application belongs to a scenario.");

    public async ValueTask InitializeAsync()
    {
        var seed = new ForecastApiFactory();
        try
        {
            var world = await AdminSupport.ImportedAsync(seed, "DEMO");
            _lead = world.User;
            _connectionId = world.ConnectionId;
            _projectId = world.ProjectId;
            _template = seed.DatabaseConnectionString;

            // The connection of the project was encrypted with the keys of the seed application; the copies need them to read it.
            _keysPath = Path.Combine(Path.GetTempPath(), "planner-api-tests-keys-shared-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_keysPath);
            foreach (var file in Directory.EnumerateFiles(seed.OwnKeysPath))
            {
                File.Copy(file, Path.Combine(_keysPath, Path.GetFileName(file)));
            }
        }
        finally
        {
            // The database can be copied only when nobody is connected to it.
            await seed.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_current is not null)
        {
            await _current.DisposeAsync();
        }

        if (_keysPath.Length > 0 && Directory.Exists(_keysPath))
        {
            Directory.Delete(_keysPath, recursive: true);
        }
    }

    /// <summary>A copy of the imported DEMO project, in an application of its own, with its team lead and <paramref name="developers"/> developers.</summary>
    internal async Task<FeedbackWorld> NewWorldAsync(int developers = 1)
    {
        if (_current is not null)
        {
            await _current.DisposeAsync();
        }

        var template = _template;
        var factory = new ForecastApiFactory(() => PostgresServer.CloneDatabase(template)) { DataProtectionKeysPath = _keysPath };
        _current = factory;

        var client = factory.CreateClient();
        var lead = await client.LoginAsync(_lead);
        var world = SyncWorld.Attach(client, lead, _connectionId, _projectId, "DEMO");

        var members = new List<Registered>();
        for (var i = 1; i <= developers; i++)
        {
            members.Add(await AdminSupport.AddMemberAsync(world, "developer", $"Developer {i}"));
        }

        return new FeedbackWorld(factory, world, members);
    }
}

[CollectionDefinition(Name)]
public sealed class FeedbackTestGroup : ICollectionFixture<FeedbackFixture>
{
    public const string Name = "feedback";
}

/// <summary>An imported issue as the database holds it.</summary>
internal sealed record StoredIssue(Guid Id, string Key, bool IsEligible, bool DeletedInTracker, DateTimeOffset? CompletedAt, int? ActiveMinutes, int? EstimateMinutes);

/// <summary>A project and the people in it, with the calls the scenarios of plan 10 make over and over.</summary>
internal sealed class FeedbackWorld(ForecastApiFactory factory, SyncWorld world, IReadOnlyList<Registered> developers)
{
    public static readonly DateTimeOffset CompletedAt = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ForecastApiFactory Factory { get; } = factory;

    public SyncWorld World { get; } = world;

    public Guid ProjectId => World.ProjectId;

    public Registered Lead => World.User;

    public IReadOnlyList<Registered> Developers { get; } = developers;

    public string ForecastsUrl(string suffix = "") => $"/api/v1/projects/{ProjectId}/forecasts{suffix}";

    public Task<HttpResponseMessage> SendAsync(Registered? user, HttpMethod method, string url, object? body = null)
        => SyncWorld.SendAsync(World.Client, method, url, user?.AccessToken, body);

    public async Task<JsonDocument> GetJsonAsync(Registered user, string url, HttpStatusCode status = HttpStatusCode.OK)
        => await (await SendAsync(user, HttpMethod.Get, url)).ExpectAsync(status);

    // A new issue of the theme "export", so that the history has analogs for it.
    public static object ExportRequest(int? estimate = 300, string title = "Export download csv archive dump") => new
    {
        title,
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        complexity = 5,
        userEstimateMinutes = estimate,
    };

    public async Task<JsonDocument> CreateForecastAsync(Registered user, object? body = null)
        => await (await SendAsync(user, HttpMethod.Post, ForecastsUrl(), body ?? ExportRequest())).ExpectAsync(HttpStatusCode.Created);

    public async Task<Guid> CreateForecastIdAsync(Registered user, object? body = null)
    {
        using var json = await CreateForecastAsync(user, body);
        json.RootElement.GetProperty("status").GetString().ShouldBe("ok", "the demo history is big enough for a forecast");
        return json.RootElement.GetProperty("id").GetGuid();
    }

    public Task<HttpResponseMessage> LinkAsync(Registered? user, Guid forecastId, string? issueKey)
        => SendAsync(user, HttpMethod.Put, ForecastsUrl($"/{forecastId}/link"), new { issueKey });

    public async Task<JsonDocument> LinkOkAsync(Registered user, Guid forecastId, string issueKey)
        => await (await LinkAsync(user, forecastId, issueKey)).ExpectAsync(HttpStatusCode.OK);

    public Task<HttpResponseMessage> UnlinkAsync(Registered user, Guid forecastId)
        => SendAsync(user, HttpMethod.Delete, ForecastsUrl($"/{forecastId}/link"));

    public Task<JsonDocument> GetForecastAsync(Registered user, Guid forecastId)
        => GetJsonAsync(user, ForecastsUrl($"/{forecastId}"));

    public Task<StoredIssue> IssueAsync(string key)
        => Factory.QueryAsync(async db =>
        {
            var issue = await db.Issues.AsNoTracking().SingleAsync(i => i.ProjectId == ProjectId && i.ExternalKey == key, Ct);
            return new StoredIssue(issue.Id, issue.ExternalKey, issue.IsEligible, issue.DeletedInTracker, issue.CompletedAt, issue.ActiveMinutes, issue.OriginalEstimateMinutes);
        });

    /// <summary>Usable completed issues of the project, shortest active time first (the order is the one of the database, not of the code under test).</summary>
    public Task<List<StoredIssue>> EligibleIssuesAsync()
        => Factory.QueryAsync(async db => (await db.Issues.AsNoTracking()
                .Where(i => i.ProjectId == ProjectId && i.IsEligible && !i.DeletedInTracker && i.CompletedAt != null)
                .OrderBy(i => i.ActiveMinutes).ThenBy(i => i.ExternalKey)
                .ToListAsync(Ct))
            .Select(issue => new StoredIssue(issue.Id, issue.ExternalKey, issue.IsEligible, issue.DeletedInTracker, issue.CompletedAt, issue.ActiveMinutes, issue.OriginalEstimateMinutes))
            .ToList());

    /// <summary>The prediction row as it is in the table.</summary>
    public Task<(Guid? LinkedIssueId, string? LinkedKey, int? Actual, DateTimeOffset? FilledAt)> StoredLinkAsync(Guid forecastId)
        => Factory.QueryAsync(async db =>
        {
            var row = await db.Predictions.AsNoTracking().SingleAsync(p => p.Id == forecastId, Ct);
            return (row.LinkedIssueId, row.LinkedExternalKey, row.ActualActiveMinutes, row.ActualFilledAt);
        });

    /// <summary>Keys of the issues of DEMO that are open in the tracker, in the order of the generator.</summary>
    public static IReadOnlyList<string> OpenKeys(bool inProgress = true)
        => [.. StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO").Issues
            .Where(issue => inProgress ? issue.CurrentStatusCategory == TrackerCategory.InProgress : issue.CurrentStatusCategory == TrackerCategory.ToDo)
            .Select(issue => issue.Key)];

    /// <summary>Usable, never reopened, not through the historical status: a completed issue whose active time the generator knows exactly.</summary>
    public static IReadOnlyList<string> PlainCompletedKeys()
        => [.. Truth.Eligible("DEMO").Where(truth => !truth.Reopened && !truth.UsesHistoricalStatus).Select(truth => truth.Key)];

    public async Task IncrementalAsync() => await World.StartSyncAcceptedAsync("incremental");

    public async Task FullAsync() => await World.StartSyncAcceptedAsync("full");

    /// <summary>Links the account to the user, the way the user does: through the API.</summary>
    public async Task LinkAccountAsync(Registered user, string accountId)
    {
        var response = await SendAsync(user, HttpMethod.Put, $"/api/v1/me/tracker-links/{ProjectId}", new { externalAccountId = accountId });
        (await response.ExpectAsync(HttpStatusCode.OK)).Dispose();
    }
}

internal static class FeedbackJson
{
    public static JsonElement? ActualOf(JsonElement forecast)
        => forecast.GetProperty("actual") is { ValueKind: not JsonValueKind.Null } actual ? actual : null;

    public static bool IsNullOrMissing(this JsonElement parent, string name)
        => !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        sorted.Length.ShouldBeGreaterThan(0);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    /// <summary>Whether actual / estimate is within [1/1.5, 1.5], written without division so that a ratio of exactly 1.5 or 2/3 is inside.</summary>
    public static bool WithinFactor(int actual, int estimate) => (actual * 2L) <= (estimate * 3L) && (actual * 3L) >= (estimate * 2L);
}
