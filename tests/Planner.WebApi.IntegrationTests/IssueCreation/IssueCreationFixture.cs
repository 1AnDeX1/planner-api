using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.IssueCreation;

/// <summary>
/// A spy in front of the demo tracker's issue creator: remembers every request that would leave Planner, and lets a test answer instead
/// of the tracker or do something while "the tracker works".
/// </summary>
public sealed class SpyTrackerIssueCreator : ITrackerIssueCreator
{
    private readonly FakeTrackerIssueCreator _inner;
    private readonly List<CreateIssueRequest> _requests = [];

    public SpyTrackerIssueCreator(FakeTrackerIssueCreator inner)
    {
        _inner = inner;
    }

    public TrackerType Type => _inner.Type;

    public IReadOnlyList<CreateIssueRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>When set, the answer of every creation.</summary>
    public Error? Failure { get; set; }

    public Func<Task>? WhileCreating { get; set; }

    public async Task<Result<CreatedIssue>> CreateIssueAsync(ConnectionInfo connection, CreateIssueRequest request, CancellationToken ct)
    {
        lock (_requests)
        {
            _requests.Add(request);
        }

        if (WhileCreating is { } hook)
        {
            await hook();
        }

        return Failure is { } failure ? failure : await _inner.CreateIssueAsync(connection, request, ct);
    }

    public void Reset()
    {
        lock (_requests)
        {
            _requests.Clear();
        }

        Failure = null;
        WhileCreating = null;
    }
}

/// <summary>The application of the import tests with the spy in place of the issue creator.</summary>
public sealed class IssueCreationApiFactory : SyncApiFactory
{
    public IssueCreationApiFactory()
    {
        Creator = new SpyTrackerIssueCreator(new FakeTrackerIssueCreator(Source));
    }

    public SpyTrackerIssueCreator Creator { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrackerIssueCreator>();
            services.AddSingleton<ITrackerIssueCreator>(Creator);
        });
    }
}

/// <summary>
/// DEMO imported once, its team lead (who owns the connection, which carries a secret), a developer and a stranger. The scenarios run one
/// after another, make forecasts of their own and set the connection as they need it (<see cref="AllowAsync"/>).
/// </summary>
public sealed class IssueCreationFixture : IAsyncLifetime
{
    public const string TrackerToken = "demo-secret-token-4711";

    internal IssueCreationApiFactory Factory { get; } = new();

    internal SyncWorld Demo { get; private set; } = null!;

    internal Registered Developer { get; private set; } = null!;

    internal Registered Stranger { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Demo = await SyncWorld.SetUpAsync(Factory, "DEMO", trackerToken: TrackerToken);
        await Demo.StartSyncAcceptedAsync("full");
        Developer = await AdminSupport.AddMemberAsync(Demo, "developer");
        Stranger = await Demo.Client.RegisterAsync();
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();

    /// <summary>Puts the spy back and switches the creation on or off, as the owner.</summary>
    internal async Task AllowAsync(bool allow = true)
    {
        Factory.Creator.Reset();
        (await SettingsAsync(Demo.Token, new { allowIssueCreation = allow })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    internal Task<HttpResponseMessage> SettingsAsync(string? token, object body)
        => SyncWorld.SendAsync(Demo.Client, HttpMethod.Put, $"/api/v1/connections/{Demo.ConnectionId}/settings", token, body);

    internal static object ForecastRequest(string title = "Export download csv archive dump", int? estimate = 300, string type = "story") => new
    {
        title,
        description = "The export of a large report times out.",
        issueType = type,
        components = new[] { "export", "nowhere" },
        labels = new[] { "export", "large files" },
        userEstimateMinutes = estimate,
    };

    /// <summary>A forecast made by <paramref name="token"/> (the team lead by default) that is not a refusal.</summary>
    internal async Task<Guid> ForecastAsync(string? token = null, object? request = null)
    {
        using var json = await (await Demo.SendAsync(HttpMethod.Post, "/forecasts", request ?? ForecastRequest(), token)).ExpectAsync(HttpStatusCode.Created);
        json.RootElement.GetProperty("status").GetString().ShouldBe("ok", json.RootElement.GetRawText());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    internal Task<HttpResponseMessage> CreateIssueAsync(Guid forecastId, object? body = null, string? token = null)
        => Demo.SendAsync(HttpMethod.Post, $"/forecasts/{forecastId}/tracker-issue", body ?? new { }, token);

    internal async Task<JsonDocument> GetForecastAsync(Guid forecastId, string? token = null)
        => await Demo.GetJsonAsync($"/forecasts/{forecastId}", token);
}

[CollectionDefinition(Name)]
public sealed class IssueCreationTestGroup : ICollectionFixture<IssueCreationFixture>
{
    public const string Name = "issue-creation";
}
