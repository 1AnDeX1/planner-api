using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Jobs;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Trackers.Fake;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// The demo tracker's data as the tests of the import need it: the standard dataset, changed in place by a test (an issue reopened,
/// removed, added) and put back with <see cref="Reset"/>. Never changes the shared standard dataset: records are copied.
/// </summary>
public sealed class MutableFakeDataSource : IFakeDataSource
{
    private IReadOnlyList<FakeProjectData> _projects = StandardFakeDataSource.Instance.Projects;

    public IReadOnlyList<FakeProjectData> Projects => _projects;

    public void Reset() => _projects = StandardFakeDataSource.Instance.Projects;

    public TrackerIssue Find(string projectKey, string issueKey)
        => _projects.Single(project => project.Key == projectKey).Issues.Single(issue => issue.Key == issueKey);

    /// <summary>Takes a completed issue back to work at <paramref name="at"/> (not done any more).</summary>
    public void Reopen(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { IsDone = false, CompletedAt = null, Resolution = null, UpdatedAt = at });

    /// <summary>Completes an open issue at <paramref name="at"/>: it counts as updated then.</summary>
    public void Complete(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { IsDone = true, CompletedAt = at, Resolution = "Done", UpdatedAt = at });

    /// <summary>Sets (or clears) the logged time of an issue; it counts as updated at <paramref name="at"/>.</summary>
    public void WithTimeSpent(string projectKey, string issueKey, int? minutes, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { TimeSpentMinutes = minutes, UpdatedAt = at });

    /// <summary>Sets (or clears) the original estimate of an issue; it counts as updated at <paramref name="at"/>.</summary>
    public void WithEstimate(string projectKey, string issueKey, int? minutes, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { OriginalEstimateMinutes = minutes, UpdatedAt = at });

    public void Remove(string projectKey, string issueKey)
        => Edit(projectKey, issues => [.. issues.Where(issue => issue.Key != issueKey)]);

    public void Add(string projectKey, params TrackerIssue[] added)
        => Edit(projectKey, issues => [.. issues, .. added]);

    public void Replace(string projectKey, string issueKey, Func<TrackerIssue, TrackerIssue> change)
        => Edit(projectKey, issues => [.. issues.Select(issue => issue.Key == issueKey ? change(issue) : issue)]);

    /// <summary>A completed issue (done an hour before <paramref name="updatedAt"/>) with a worklog of 120 minutes and an estimate of 90.</summary>
    public static TrackerIssue Completed(string projectKey, int number, DateTimeOffset updatedAt, int? timeSpentMinutes = 120, int? estimateMinutes = 90)
    {
        var created = updatedAt.AddDays(-3);

        return new TrackerIssue(
            ExternalId: (30000 + number).ToString(CultureInfo.InvariantCulture),
            Key: $"{projectKey}-{number}",
            IssueType: "Task",
            Priority: "Medium",
            ParentKey: null,
            Summary: $"Task number {number}",
            DescriptionPlain: "A hand-made issue.",
            Components: ["api"],
            Labels: ["test"],
            CreatedAt: created,
            UpdatedAt: updatedAt,
            IsDone: true,
            CompletedAt: updatedAt.AddHours(-1),
            CompletionBeforeCreated: false,
            Resolution: "Done",
            OriginalEstimateMinutes: estimateMinutes,
            TimeSpentMinutes: timeSpentMinutes,
            StoryPoints: null,
            Snapshot: new CreationSnapshot("Task", ["api"], ["test"], $"Task number {number}", "A hand-made issue."),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialAssigneeId: null,
            InitialStoryPoints: null,
            BotAccountIds: ["bot-automation"],
            Changes: []);
    }

    private void Edit(string projectKey, Func<IReadOnlyList<TrackerIssue>, IReadOnlyList<TrackerIssue>> change)
        => _projects = [.. _projects.Select(project => project.Key == projectKey ? project with { Issues = change(project.Issues) } : project)];
}

/// <summary>Counts every call to the tracker: a recomputation must not make any.</summary>
public sealed class CountingTrackerAdapter : ITrackerAdapter
{
    public CountingTrackerAdapter(FakeTrackerAdapter inner)
    {
        Inner = inner;
    }

    private int _calls;

    public FakeTrackerAdapter Inner { get; }

    public int Calls => Volatile.Read(ref _calls);

    public void ResetCounts()
    {
        BeforeFetch = null;
        ListingFailure = null;
        Interlocked.Exchange(ref _calls, 0);
    }

    /// <summary>When set, listing the completed issues fails with it: how a test makes the tracker refuse an import.</summary>
    public Error? ListingFailure { get; set; }

    /// <summary>Runs before the issues of a batch are fetched: how a test acts in the middle of an import.</summary>
    public Func<Task>? BeforeFetch { get; set; }

    public TrackerType Type => Inner.Type;

    public TrackerCapabilities Capabilities => Inner.Capabilities;

    public Task<Result<ConnectionCheck>> TestConnectionAsync(ConnectionInfo connection, CancellationToken ct)
    {
        Count();
        return Inner.TestConnectionAsync(connection, ct);
    }

    public Task<Result<IReadOnlyList<TrackerProject>>> ListProjectsAsync(ConnectionInfo connection, CancellationToken ct)
    {
        Count();
        return Inner.ListProjectsAsync(connection, ct);
    }


    public Task<Result<TrackerIdPage>> ListCompletedIssueIdsAsync(
        ConnectionInfo connection, string projectKey, DateTimeOffset? updatedSince, string? pageToken, CancellationToken ct)
    {
        Count();
        return ListingFailure is { } failure
            ? Task.FromResult<Result<TrackerIdPage>>(failure)
            : Inner.ListCompletedIssueIdsAsync(connection, projectKey, updatedSince, pageToken, ct);
    }

    public async Task<Result<IReadOnlyList<TrackerIssue>>> GetIssuesWithHistoryAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        Count();
        if (BeforeFetch is { } act)
        {
            await act();
        }

        return await Inner.GetIssuesWithHistoryAsync(connection, projectKey, externalIds, ct);
    }

    public Task<Result<TrackerIssue?>> GetIssueByKeyAsync(ConnectionInfo connection, string projectKey, string issueKey, CancellationToken ct)
    {
        Count();
        return Inner.GetIssueByKeyAsync(connection, projectKey, issueKey, ct);
    }

    public Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct)
    {
        Count();
        return Inner.FindPersonsAsync(connection, query, ct);
    }

    public Task<Result<TrackerBacklogPage>> SearchOpenIssuesAsync(
        ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct)
    {
        Count();
        return Inner.SearchOpenIssuesAsync(connection, projectKey, query, ct);
    }

    // Building an address makes no call to the tracker, and the import does it for every issue.
    public Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey)
        => Inner.BuildIssueUrl(connection, projectKey, issueKey);

    private void Count() => Interlocked.Increment(ref _calls);
}

/// <summary>
/// Stands in for Hangfire. Inline (the default): the job runs at once, in a scope of its own, when it is queued, so that a request
/// that starts a run returns after the run has ended. Manual: jobs wait until <see cref="RunPendingAsync"/>, which is how a test
/// sees a run that is still active.
/// </summary>
public sealed class TestJobScheduler : IJobScheduler
{
    private readonly Func<IServiceScopeFactory> _scopes;

    public TestJobScheduler(Func<IServiceScopeFactory> scopes)
    {
        _scopes = scopes;
    }

    private readonly object _gate = new();
    private readonly List<Guid> _pending = [];
    private int _counter;

    public bool Manual { get; set; }

    public IReadOnlyList<Guid> Pending
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending];
            }
        }
    }

    public string EnqueueSync(Guid syncRunId)
    {
        var number = Interlocked.Increment(ref _counter);
        if (Manual)
        {
            lock (_gate)
            {
                _pending.Add(syncRunId);
            }

            return $"manual-{number}";
        }

        RunAsync(syncRunId).GetAwaiter().GetResult();
        return $"inline-{number}";
    }

    public async Task RunPendingAsync()
    {
        Guid[] jobs;
        lock (_gate)
        {
            jobs = [.. _pending];
            _pending.Clear();
        }

        foreach (var id in jobs)
        {
            await RunAsync(id);
        }
    }

    private async Task RunAsync(Guid syncRunId)
    {
        await using var scope = _scopes().CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SyncJob>().RunAsync(syncRunId, CancellationToken.None);
    }
}

/// <summary>Remembers the projects whose cluster model was asked to be built in the background; the test runs the job itself (nothing goes to Hangfire).</summary>
public sealed class RecordingModelWarmer : IForecastModelWarmer
{
    private readonly List<Guid> _requested = [];

    public IReadOnlyList<Guid> Requested
    {
        get
        {
            lock (_requested)
            {
                return [.. _requested];
            }
        }
    }

    public void Request(Guid projectId)
    {
        lock (_requested)
        {
            _requested.Add(projectId);
        }
    }
}

/// <summary>The application with the demo tracker's data under the test's control, a job scheduler that runs jobs in the test, and no demo seed.</summary>
public class SyncApiFactory : DatabaseApiFactory
{
    public SyncApiFactory() : this(null)
    {
    }

    /// <param name="database">Where the database comes from (see <see cref="DatabaseApiFactory"/>).</param>
    protected SyncApiFactory(Func<string>? database) : base(database)
    {
        Adapter = new CountingTrackerAdapter(new FakeTrackerAdapter(Source));
        Scheduler = new TestJobScheduler(() => Services.GetRequiredService<IServiceScopeFactory>());
    }

    public MutableFakeDataSource Source { get; } = new();

    public CountingTrackerAdapter Adapter { get; }

    public TestJobScheduler Scheduler { get; }

    public RecordingModelWarmer Warmer { get; } = new();

    protected virtual IReadOnlyDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    protected sealed override IReadOnlyDictionary<string, string?> Overrides
    {
        get
        {
            var settings = new Dictionary<string, string?>
            {
                ["Hangfire:ServerEnabled"] = "false",
                ["Seed:Demo"] = "false",
            };
            foreach (var (key, value) in ExtraSettings)
            {
                settings[key] = value;
            }

            return settings;
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFakeDataSource>();
            services.AddSingleton<IFakeDataSource>(Source);

            services.RemoveAll<ITrackerAdapter>();
            services.AddSingleton<ITrackerAdapter>(Adapter);

            services.RemoveAll<IJobScheduler>();
            services.AddSingleton<IJobScheduler>(Scheduler);

            services.RemoveAll<IForecastModelWarmer>();
            services.AddSingleton<IForecastModelWarmer>(Warmer);
        });
    }

    /// <summary>Puts everything the tests change back: the data, the call counter, the scenario counters, inline jobs.</summary>
    public void ResetScenario()
    {
        Source.Reset();
        Adapter.ResetCounts();
        Adapter.Inner.ResetScenarios();
        Scheduler.Manual = false;
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

/// <summary>Real Hangfire: the server runs in the test host and executes the jobs.</summary>
public sealed class HangfireApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "true",
        ["Hangfire:WorkerCount"] = "2",
        ["Seed:Demo"] = "false",
    };

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}


/// <summary>A user with a connection to the demo tracker and one linked project: the setting of every scenario.</summary>
internal sealed class SyncWorld
{
    private const string DemoHost = "https://demo.fake.local";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private SyncWorld(HttpClient client, Registered user, Guid connectionId, Guid projectId, string projectKey)
    {
        Client = client;
        User = user;
        ConnectionId = connectionId;
        ProjectId = projectId;
        ProjectKey = projectKey;
    }

    /// <summary>The same setting in another application, over a copy of the database where it was made: the ids are the ones of the copy.</summary>
    public static SyncWorld Attach(HttpClient client, Registered user, Guid connectionId, Guid projectId, string projectKey)
        => new(client, user, connectionId, projectId, projectKey);

    public HttpClient Client { get; }

    /// <summary>The team lead of the project.</summary>
    public Registered User { get; }

    public Guid ConnectionId { get; }

    public Guid ProjectId { get; }

    public string ProjectKey { get; }

    public string Token => User.AccessToken;

    public static async Task<SyncWorld> SetUpAsync(DatabaseApiFactory factory, string projectKey = "DEMO", string host = DemoHost, string? trackerToken = null)
    {
        var client = factory.CreateClient();
        var user = await client.RegisterAsync();

        // With a token the connection carries a secret (which must stay out of everything the system says); without, there are none.
        object body = trackerToken is null
            ? new { trackerType = "fake", displayName = "Demo tracker", baseUrl = host, authMode = "none" }
            : new { trackerType = "fake", displayName = "Demo tracker", baseUrl = host, authMode = "apiToken", credentials = new { email = "ann@example.com", token = trackerToken } };
        var connection = await SendAsync(client, HttpMethod.Post, "/api/v1/connections", user.AccessToken, body);
        connection.StatusCode.ShouldBe(HttpStatusCode.Created, await connection.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var connectionJson = await connection.ReadJsonAsync();
        var connectionId = connectionJson.RootElement.GetProperty("id").GetGuid();

        var externalProjectId = FakeDatasetSpec.Projects.Single(project => project.Key == projectKey).ExternalId;
        var created = await SendAsync(client, HttpMethod.Post, "/api/v1/projects", user.AccessToken, new { connectionId, externalProjectId });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var projectJson = await created.ReadJsonAsync();

        return new SyncWorld(client, user, connectionId, projectJson.RootElement.GetProperty("id").GetGuid(), projectKey);
    }

    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Web);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? token = null)
        => SendAsync(Client, method, $"/api/v1/projects/{ProjectId}{path}", token ?? Token, body);

    public Task<HttpResponseMessage> StartSyncAsync(string kind, string? token = null)
        => SendAsync(HttpMethod.Post, "/sync", new { kind }, token);

    /// <summary>Starts a run and expects <c>202</c>; returns the id of the run.</summary>
    public async Task<Guid> StartSyncAcceptedAsync(string kind)
    {
        var response = await StartSyncAsync(kind);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var json = await response.ReadJsonAsync();
        return json.RootElement.GetProperty("syncRunId").GetGuid();
    }

    public async Task<JsonDocument> GetJsonAsync(string path, string? token = null)
    {
        var response = await SendAsync(HttpMethod.Get, path, null, token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return await response.ReadJsonAsync();
    }

    /// <summary>Adds another user to the project with the given role (there is no API for it yet).</summary>
    public static async Task<Registered> AddMemberAsync(SyncApiFactory factory, SyncWorld world, ProjectRole role)
    {
        var user = await world.Client.RegisterAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = await db.Projects.Include(p => p.Members).SingleAsync(p => p.Id == world.ProjectId, TestContext.Current.CancellationToken);
        project.AddMember(user.UserId, role, world.User.UserId, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return user;
    }

    public async Task<SyncRun> LastRunAsync(SyncApiFactory factory)
        => await factory.QueryAsync(db => db.SyncRuns.AsNoTracking()
            .Where(run => run.ProjectId == ProjectId)
            .OrderByDescending(run => run.StartedAt)
            .ThenByDescending(run => run.Id)
            .FirstAsync(TestContext.Current.CancellationToken));
}

/// <summary>What the generator says about the demo projects, translated to the vocabulary of the database.</summary>
internal static class Truth
{
    public static FakeDataset Dataset => StandardFakeDataSource.Dataset;

    public static FakeProjectTruth Of(string projectKey) => Dataset.Truth[projectKey];

    public static IReadOnlyList<FakeIssueTruth> Completed(string projectKey) => [.. Of(projectKey).Issues.Where(truth => truth.Category != FakeIssueCategory.Open)];

    public static IReadOnlyList<FakeIssueTruth> Eligible(string projectKey) => [.. Of(projectKey).Issues.Where(truth => truth.Category == FakeIssueCategory.Eligible)];

    public static IneligibleReason? ReasonOf(FakeIssueCategory category) => category switch
    {
        FakeIssueCategory.ExcludedResolution => IneligibleReason.ExcludedResolution,
        FakeIssueCategory.BelowMinThreshold => IneligibleReason.BelowMinThreshold,
        FakeIssueCategory.NoTarget => IneligibleReason.NoTarget,
        FakeIssueCategory.SnapshotInconsistent => IneligibleReason.SnapshotInconsistent,
        _ => null,
    };

    /// <summary>The reasons the generator built in, with their counts.</summary>
    public static Dictionary<IneligibleReason, int> IneligibleCounts(string projectKey)
        => Completed(projectKey)
            .Select(truth => ReasonOf(truth.Category))
            .OfType<IneligibleReason>()
            .GroupBy(reason => reason)
            .ToDictionary(group => group.Key, group => group.Count());

    public static FakeProjectData Project(string projectKey) => Dataset.Projects.Single(project => project.Key == projectKey);

    public static TrackerIssue Issue(string projectKey, string issueKey) => Project(projectKey).Issues.Single(issue => issue.Key == issueKey);
}
