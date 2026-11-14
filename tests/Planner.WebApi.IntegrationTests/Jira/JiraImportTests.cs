using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Application.Abstractions.Jobs;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Features.Connections;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Rows;
using Planner.Infrastructure.Trackers.Jira.TestSupport;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Jira;

/// <summary>The real application with the real Jira adapter (registered by the composition root) and jobs that run in the test.</summary>
public sealed class JiraApiFactory : DatabaseApiFactory
{
    public JiraApiFactory()
    {
        Scheduler = new TestJobScheduler(() => Services.GetRequiredService<IServiceScopeFactory>());
    }

    public TestJobScheduler Scheduler { get; }

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "false",
        ["Seed:Demo"] = "false",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IJobScheduler>();
            services.AddSingleton<IJobScheduler>(Scheduler);
        });
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

/// <summary>
/// Plan 08, test 15: the whole import of SMALL through the Jira adapter, over HTTP to a WireMock server that speaks Jira's format. The rest of
/// the system must not notice that the tracker is another one: the numbers are those of the generator's truth, as for the demo tracker.
/// </summary>
public class JiraImportTests(JiraApiFactory factory) : IClassFixture<JiraApiFactory>, IDisposable
{
    private const string Token = "tok-import-9f8e7d6c5b4a";

    private readonly JiraDatasetServer _jira = JiraDatasetServer.Start();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _jira.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The connection is made straight in the database: the policy that allows only https and the hosts of Atlassian lives in the validator of
    /// <c>CreateConnection</c>, so a connection to a local server is possible only this way. Everything after that is the ordinary use cases.
    /// </summary>
    private async Task<SyncWorld> SetUpAsync(string projectKey)
    {
        var client = factory.CreateClient();
        var user = await client.RegisterAsync();

        Guid connectionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
            var credentials = ConnectionCredentialsCodec.Serialize(new ApiTokenCredentials(JiraDatasetServer.ValidEmail, Token));
            var connection = TrackerConnection.Create(user.UserId, TrackerType.Jira, "Mock Jira", _jira.Url, AuthMode.ApiToken, protector.Protect(credentials), null, DateTimeOffset.UtcNow);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TrackerConnections.Add(connection);
            await db.SaveChangesAsync(Ct);
            connectionId = connection.Id;
        }

        var externalProjectId = StandardProject(projectKey);
        var created = await SyncWorld.SendAsync(client, HttpMethod.Post, "/api/v1/projects", user.AccessToken, new { connectionId, externalProjectId });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        using var json = await created.ReadJsonAsync();
        return SyncWorld.Attach(client, user, connectionId, json.RootElement.GetProperty("id").GetGuid(), projectKey);
    }

    private static string StandardProject(string key) => Truth.Project(key).ExternalId;

    private Task<List<Issue>> StoredIssuesAsync(Guid projectId)
        => factory.QueryAsync(db => db.Issues.AsNoTracking().Where(issue => issue.ProjectId == projectId).ToListAsync(Ct));

    [DockerFact]
    public async Task FullImport_OfSmall_ThroughJira_GivesTheNumbersOfTheGeneratorsTruth()
    {
        var world = await SetUpAsync("SMALL");

        var runId = await world.StartSyncAcceptedAsync("full");

        var run = await factory.QueryAsync(db => db.SyncRuns.AsNoTracking().SingleAsync(item => item.Id == runId, Ct));
        run.Status.ShouldBe(SyncStatus.Succeeded, run.ErrorCode);

        var completed = Truth.Completed("SMALL");
        var issues = await StoredIssuesAsync(world.ProjectId);

        issues.Count.ShouldBe(15);
        issues.Select(issue => issue.ExternalKey).Order().ShouldBe(completed.Select(truth => truth.Key).Order());
        issues.Count(issue => issue.IsEligible).ShouldBe(Truth.Eligible("SMALL").Count);
        issues.Where(issue => !issue.IsEligible)
            .GroupBy(issue => issue.IneligibleReason!.Value)
            .Select(group => (Reason: group.Key, Count: group.Count()))
            .OrderBy(pair => pair.Reason)
            .ShouldBe(Truth.IneligibleCounts("SMALL").Select(pair => (Reason: pair.Key, Count: pair.Value)).OrderBy(pair => pair.Reason));

        var mismatches = issues
            .Where(issue => issue.ActiveMinutes != Truth.Of("SMALL").ByKey(issue.ExternalKey).ActiveMinutes)
            .Select(issue => $"{issue.ExternalKey}: stored {issue.ActiveMinutes}, truth {Truth.Of("SMALL").ByKey(issue.ExternalKey).ActiveMinutes}")
            .ToArray();
        mismatches.ShouldBeEmpty();
        issues.ShouldAllBe(issue => issue.CompletedAt != null);
    }

    [DockerFact]
    public async Task FullImport_ThroughJira_StoresNoNamesOrEmailAddresses_AndNoSecret_AnywhereInTheDatabase()
    {
        var world = await SetUpAsync("SMALL");
        await world.StartSyncAcceptedAsync("full");

        var rawHistory = await factory.QueryAsync(async db => await db.Set<IssueRawHistoryRow>()
            .Join(db.Issues.Where(issue => issue.ProjectId == world.ProjectId), row => row.IssueId, issue => issue.Id, (row, _) => row.Payload)
            .ToListAsync(Ct));
        var people = await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().Where(person => person.ConnectionId == world.ConnectionId).Select(person => person.ExternalAccountId).ToListAsync(Ct));
        var stored = await factory.QueryAsync(db => db.Issues.AsNoTracking().Where(issue => issue.ProjectId == world.ProjectId).Select(issue => issue.Url + "|" + issue.ExternalKey).ToListAsync(Ct));

        rawHistory.Count.ShouldBe(15);
        string[] personal = ["Olena", "Kovalenko", "Taras", "Bondar", "Iryna", "Melnyk", "Andrii", "Shevchenko", "Maryna", "Tkachenko", "Dmytro", "Lysenko", "@example.com"];
        foreach (var text in personal)
        {
            string.Join('\n', rawHistory).ShouldNotContain(text, Case.Insensitive);
            string.Join('\n', people).ShouldNotContain(text, Case.Insensitive);
        }

        people.ShouldAllBe(account => account.StartsWith("acc-", StringComparison.Ordinal) || account == "bot-automation");
        stored.ShouldAllBe(text => !text.Contains(Token, StringComparison.Ordinal));

        var bots = await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().Where(person => person.ConnectionId == world.ConnectionId && person.IsBot).Select(person => person.ExternalAccountId).ToListAsync(Ct));
        bots.ShouldBe(["bot-automation"], "the automation account is a bot because Jira says its type is app");
    }

    [DockerFact]
    public async Task IncrementalImport_ThroughJira_ChangesNothingThatDidNotChange()
    {
        var world = await SetUpAsync("SMALL");
        await world.StartSyncAcceptedAsync("full");
        var before = (await StoredIssuesAsync(world.ProjectId)).ToDictionary(issue => issue.ExternalKey, issue => (issue.ActiveMinutes, issue.IsEligible));

        var runId = await world.StartSyncAcceptedAsync("incremental");

        var run = await factory.QueryAsync(db => db.SyncRuns.AsNoTracking().SingleAsync(item => item.Id == runId, Ct));
        run.Status.ShouldBe(SyncStatus.Succeeded, run.ErrorCode);
        var after = (await StoredIssuesAsync(world.ProjectId)).ToDictionary(issue => issue.ExternalKey, issue => (issue.ActiveMinutes, issue.IsEligible));
        after.ShouldBe(before);
    }

    [DockerFact]
    public async Task WhenJiraRejectsTheCredentials_TheRunFails_WithTheCodeOfTheTracker_NotAnInternalError()
    {
        var client = factory.CreateClient();
        var user = await client.RegisterAsync();
        Guid connectionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
            var credentials = ConnectionCredentialsCodec.Serialize(new ApiTokenCredentials(JiraDatasetServer.RejectedEmail, Token));
            var connection = TrackerConnection.Create(user.UserId, TrackerType.Jira, "Rejected", _jira.Url, AuthMode.ApiToken, protector.Protect(credentials), null, DateTimeOffset.UtcNow);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TrackerConnections.Add(connection);
            await db.SaveChangesAsync(Ct);
            connectionId = connection.Id;
        }

        var response = await SyncWorld.SendAsync(client, HttpMethod.Post, "/api/v1/projects", user.AccessToken, new { connectionId, externalProjectId = StandardProject("SMALL") });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "a tracker's 401 is never a 401 of Planner");
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("code").GetString().ShouldBe("tracker.credentials_rejected");
    }
}
