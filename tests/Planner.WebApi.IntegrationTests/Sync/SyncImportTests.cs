using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// Import and recomputation end to end: HTTP, the use cases, a real PostgreSQL, the demo tracker. Every number is checked against
/// <see cref="Truth"/> (what the generator built the data to be), not against a constant.
/// </summary>
[Trait("UC", "UC-01")]
public class SyncImportTests : IClassFixture<SyncApiFactory>
{
    private readonly SyncApiFactory _factory;

    public SyncImportTests(SyncApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly int[] NewNumbers = [9001, 9002, 9003];

    private async Task<SyncWorld> ImportedAsync(string key = "DEMO")
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, key);
        await world.StartSyncAcceptedAsync("full");
        return world;
    }

    private Task<List<Issue>> StoredIssuesAsync(Guid projectId)
        => _factory.QueryAsync(db => db.Issues.AsNoTracking().Where(issue => issue.ProjectId == projectId).ToListAsync(Ct));

    private Task<Project> ProjectAsync(Guid projectId)
        => _factory.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(project => project.Id == projectId, Ct));

    private static string Checksum(IEnumerable<Issue> issues)
    {
        var text = string.Join("\n", issues.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => $"{issue.ExternalKey}|{issue.TargetMinutes}|{issue.TargetSource}|{issue.IsEligible}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // ---- 1. the full import of DEMO -------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task FullImport_OfDemo_StoresWhatTheGeneratorBuilt()
    {
        var world = await ImportedAsync();
        var completed = Truth.Completed("DEMO");
        var issues = await StoredIssuesAsync(world.ProjectId);
        var project = await ProjectAsync(world.ProjectId);

        // 700 completed issues, none of the open ones; 640 are eligible and the others fall into the built-in reasons.
        issues.Count.ShouldBe(completed.Count);
        issues.Select(issue => issue.ExternalKey).Order().ShouldBe(completed.Select(truth => truth.Key).Order());
        issues.Count(issue => issue.IsEligible).ShouldBe(Truth.Eligible("DEMO").Count);
        issues.Where(issue => !issue.IsEligible)
            .GroupBy(issue => issue.IneligibleReason!.Value)
            .Select(group => (Reason: group.Key, Count: group.Count()))
            .OrderBy(pair => pair.Reason)
            .ShouldBe(Truth.IneligibleCounts("DEMO").Select(pair => (Reason: pair.Key, Count: pair.Value)).OrderBy(pair => pair.Reason));

        // The target time of every issue and its source are the ones the generator promised: no exceptions.
        var mismatches = issues
            .Where(issue =>
            {
                var truth = Truth.Of("DEMO").ByKey(issue.ExternalKey);
                return issue.TargetMinutes != truth.TargetMinutes || issue.TargetSource != truth.TargetSource;
            })
            .Select(issue =>
            {
                var truth = Truth.Of("DEMO").ByKey(issue.ExternalKey);
                return $"{issue.ExternalKey}: stored {issue.TargetMinutes} ({issue.TargetSource}), truth {truth.TargetMinutes} ({truth.TargetSource})";
            })
            .ToArray();
        mismatches.ShouldBeEmpty();

        issues.ShouldAllBe(issue => issue.IsDone);
        issues.ShouldAllBe(issue => issue.CompletedAt != null);
        issues.ShouldAllBe(issue => !issue.CompletionBeforeCreated);
        issues.ShouldAllBe(issue => !issue.DeletedInTracker);

        // The source of the target among the eligible issues is what the generator built.
        // Compared in the order of the source: the order of the rows the database gives is not defined, and Shouldly compares dictionaries in order.
        issues.Where(issue => issue.IsEligible).GroupBy(issue => issue.TargetSource!.Value)
            .Select(group => (Source: group.Key, Count: group.Count()))
            .OrderBy(pair => pair.Source)
            .ShouldBe(Truth.Eligible("DEMO").GroupBy(truth => truth.TargetSource!.Value)
                .Select(group => (Source: group.Key, Count: group.Count()))
                .OrderBy(pair => pair.Source));

        // The story points of the snapshot come from the creation or from the first time they were set.
        issues.Where(issue => issue.Features!.StoryPointsOrigin == StoryPointsOrigin.Creation).Select(issue => issue.ExternalKey).Order()
            .ShouldBe(Truth.Completed("DEMO").Where(truth => truth.StoryPointsOrigin == StoryPointsOrigin.Creation).Select(truth => truth.Key).Order());

        // The first import builds the complexity mapping and applies it to every issue.
        project.ComplexityMapping.Source.ShouldBe(ComplexitySource.Auto);
        project.ComplexityMapping.Rules.ShouldNotBeEmpty();
        project.ComplexityMappingVersion.ShouldBe(1);
        issues.ShouldAllBe(issue => issue.Features != null && issue.Features.ComplexityMappingVersion == 1);
        foreach (var issue in issues)
        {
            if (issue.Features!.StoryPoints is null)
            {
                issue.Features.Complexity.ShouldBeNull(issue.ExternalKey);
            }
            else
            {
                issue.Features.Complexity.ShouldNotBeNull(issue.ExternalKey);
                issue.Features.Complexity!.Value.ShouldBeInRange(1, 10, issue.ExternalKey);
            }
        }

        issues.Count(issue => issue.Features!.StoryPoints is null).ShouldBeGreaterThan(0);
        issues.ShouldAllBe(issue => issue.Features!.Tokens.Count > 0);
        issues.ShouldAllBe(issue => issue.Features!.FeatureVersion == IssueFeatures.CurrentVersion);

        // Six people and the bot; the bot is never the primary person.
        var people = await _factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().Where(person => person.ConnectionId == world.ConnectionId).ToListAsync(Ct));
        people.Where(person => !person.IsBot).Select(person => person.ExternalAccountId).Order().ShouldBe(["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"]);
        people.Where(person => person.IsBot).Select(person => person.ExternalAccountId).ShouldBe(["bot-automation"]);
        var botIds = people.Where(person => person.IsBot).Select(person => person.Id).ToHashSet();
        issues.Where(issue => issue.PrimaryPersonId is not null).ShouldAllBe(issue => !botIds.Contains(issue.PrimaryPersonId!.Value));
        issues.Count(issue => issue.PrimaryPersonId is not null).ShouldBeGreaterThan(completed.Count / 2);

        // The run, and what the project remembers of it.
        var run = await world.LastRunAsync(_factory);
        run.Kind.ShouldBe(SyncKind.Full);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.FetchedCount.ShouldBe(completed.Count);
        run.UpsertedCount.ShouldBe(completed.Count);
        run.EligibleCount.ShouldBe(Truth.Eligible("DEMO").Count);
        run.IneligibleCount.ShouldBe(completed.Count - Truth.Eligible("DEMO").Count);
        run.Error.ShouldBeNull();
        run.RequestedByUserId.ShouldBe(world.User.UserId);
        run.HangfireJobId.ShouldStartWith("inline-");
        run.WatermarkBefore.ShouldBeNull();
        run.WatermarkAfter.ShouldBe(project.SyncWatermark);

        project.IndexVersion.ShouldBeGreaterThan(1);
        project.LastFullSyncAt.ShouldNotBeNull();
        project.SyncWatermark.ShouldBe(Truth.Project("DEMO").Issues.Where(issue => issue.IsDone).Max(issue => issue.UpdatedAt));
    }

    // ---- 2. idempotence -------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task FullImport_Twice_GivesTheSameData_AndRaisesTheIndexVersionAgain()
    {
        var world = await ImportedAsync();
        var firstIssues = await StoredIssuesAsync(world.ProjectId);
        var firstProject = await ProjectAsync(world.ProjectId);
        var firstPeople = await _factory.QueryAsync(db => db.TrackerPeople.CountAsync(Ct));

        await world.StartSyncAcceptedAsync("full");

        var secondIssues = await StoredIssuesAsync(world.ProjectId);
        var secondProject = await ProjectAsync(world.ProjectId);
        secondIssues.Count.ShouldBe(firstIssues.Count);
        Checksum(secondIssues).ShouldBe(Checksum(firstIssues));
        secondIssues.Select(issue => issue.Id).Order().ShouldBe(firstIssues.Select(issue => issue.Id).Order(), "the same issues are updated, not replaced");
        (await _factory.QueryAsync(db => db.TrackerPeople.CountAsync(Ct))).ShouldBe(firstPeople);
        secondProject.IndexVersion.ShouldBeGreaterThan(firstProject.IndexVersion);
        secondProject.ComplexityMappingVersion.ShouldBe(firstProject.ComplexityMappingVersion);
        secondProject.ComplexityMapping.Rules.Count.ShouldBe(firstProject.ComplexityMapping.Rules.Count);

        var runs = await _factory.QueryAsync(db => db.SyncRuns.AsNoTracking().Where(run => run.ProjectId == world.ProjectId).ToListAsync(Ct));
        runs.Count.ShouldBe(2);
        runs.ShouldAllBe(run => run.Status == SyncStatus.Succeeded);
    }

    // ---- 3. incremental -------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task IncrementalImport_TakesTheNewIssues_AndOnlyThoseThatChangedSinceTheWatermark()
    {
        var world = await ImportedAsync();
        var project = await ProjectAsync(world.ProjectId);
        var watermark = project.SyncWatermark!.Value;
        var before = (await StoredIssuesAsync(world.ProjectId)).Count;

        var added = NewNumbers.Select((number, index) => MutableFakeDataSource.Completed("DEMO", number, watermark.AddDays(1 + index))).ToArray();
        _factory.Source.Add("DEMO", added);
        var overlap = _factory.Source.Projects.Single(p => p.Key == "DEMO").Issues
            .Count(issue => issue.IsDone && issue.UpdatedAt >= watermark - TimeSpan.FromMinutes(10) && !added.Contains(issue));
        overlap.ShouldBeGreaterThan(0, "the latest issue of the full import is inside the window of the overlap");

        await world.StartSyncAcceptedAsync("incremental");

        var run = await world.LastRunAsync(_factory);
        run.Kind.ShouldBe(SyncKind.Incremental);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.FetchedCount.ShouldBe(3 + overlap);
        run.UpsertedCount.ShouldBe(3 + overlap);
        run.WatermarkBefore.ShouldBe(watermark);
        run.WatermarkAfter.ShouldBe(added.Max(issue => issue.UpdatedAt));
        (await StoredIssuesAsync(world.ProjectId)).Count.ShouldBe(before + 3);
        (await ProjectAsync(world.ProjectId)).IndexVersion.ShouldBeGreaterThan(project.IndexVersion);
    }

    [DockerFact]
    public async Task IncrementalImport_WithNothingNew_ChangesNoIndexVersion()
    {
        var world = await ImportedAsync("SMALL");
        var project = await ProjectAsync(world.ProjectId);

        await world.StartSyncAcceptedAsync("incremental");

        // Only the latest issue is inside the window of the overlap: it is written again, which is something, so the index moves.
        var run = await world.LastRunAsync(_factory);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.UpsertedCount.ShouldBeGreaterThan(0);
        (await ProjectAsync(world.ProjectId)).SyncWatermark.ShouldBe(project.SyncWatermark);
        (await StoredIssuesAsync(world.ProjectId)).Count.ShouldBe(Truth.Completed("SMALL").Count);
    }

    [DockerFact]
    public async Task StartSync_IncrementalBeforeAFullImport_IsRejected()
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");

        var response = await world.StartSyncAsync("incremental");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("errors").GetProperty("kind")[0].GetString().ShouldBe("full_required");
    }

    [DockerTheory]
    [InlineData("weekly")]
    [InlineData("")]
    public async Task StartSync_UnknownKind_IsRejected(string kind)
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");

        var response = await world.StartSyncAsync(kind);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("errors").GetProperty("kind")[0].GetString().ShouldBe(kind.Length == 0 ? "required" : "invalid");
    }

    // ---- 4. reopening and deleting --------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task FullImport_ARepoenedIssueIsNotCompleted_ADeletedOneIsMarked_AndItComesBack()
    {
        var world = await ImportedAsync();
        var firstEligible = (await StoredIssuesAsync(world.ProjectId)).Count(issue => issue.IsEligible);
        var keys = Truth.Eligible("DEMO").Take(2).Select(truth => truth.Key).ToArray();
        var (reopenedKey, deletedKey) = (keys[0], keys[1]);
        var deletedIssue = _factory.Source.Find("DEMO", deletedKey);

        _factory.Source.Reopen("DEMO", reopenedKey, new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero));
        _factory.Source.Remove("DEMO", deletedKey);
        await world.StartSyncAcceptedAsync("full");

        var issues = await StoredIssuesAsync(world.ProjectId);
        var reopened = issues.Single(issue => issue.ExternalKey == reopenedKey);
        reopened.IsDone.ShouldBeFalse();
        reopened.CompletedAt.ShouldBeNull();
        reopened.IsEligible.ShouldBeFalse();
        reopened.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        reopened.DeletedInTracker.ShouldBeFalse();

        var deleted = issues.Single(issue => issue.ExternalKey == deletedKey);
        deleted.DeletedInTracker.ShouldBeTrue();
        deleted.IsEligible.ShouldBeTrue("the data of a deleted issue stays as it was");
        issues.Count.ShouldBe(Truth.Completed("DEMO").Count);

        // Neither is counted any more: not in the readiness, not in the data quality report, not in the facets.
        using (var projectJson = await world.GetJsonAsync(string.Empty))
        {
            projectJson.RootElement.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(firstEligible - 2);
        }

        using (var quality = await world.GetJsonAsync("/data-quality"))
        {
            quality.RootElement.GetProperty("eligibleCount").GetInt32().ShouldBe(firstEligible - 2);
            quality.RootElement.GetProperty("completedCount").GetInt32().ShouldBe(Truth.Completed("DEMO").Count - 2);
            quality.RootElement.GetProperty("eligibleByType").EnumerateArray().Sum(group => group.GetProperty("count").GetInt32()).ShouldBe(firstEligible - 2);
        }

        using (var facets = await world.GetJsonAsync("/facets"))
        {
            facets.RootElement.GetProperty("issueTypes").EnumerateArray().Sum(group => group.GetProperty("count").GetInt32()).ShouldBe(firstEligible - 2);
        }

        // It comes back: the flag is removed.
        _factory.Source.Add("DEMO", deletedIssue);
        await world.StartSyncAcceptedAsync("full");

        var again = (await StoredIssuesAsync(world.ProjectId)).Single(issue => issue.ExternalKey == deletedKey);
        again.DeletedInTracker.ShouldBeFalse();
        again.IsEligible.ShouldBeTrue();
        using var projectAfter = await world.GetJsonAsync(string.Empty);
        projectAfter.RootElement.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(firstEligible - 1);
    }

    // ---- 5. the target time follows the tracker -------------------------------------------------------------------------------

    [DockerFact]
    public async Task ALaterWorklog_ChangesTheTarget_AndAnEstimateOnlyIssueBecomesAWorklogOne()
    {
        var world = await ImportedAsync("SMALL");
        var project = await ProjectAsync(world.ProjectId);
        var watermark = project.SyncWatermark!.Value;
        var estimateOnly = Truth.Eligible("SMALL").First(truth => truth.TargetSource == TargetSource.Estimate).Key;
        var worklog = Truth.Eligible("SMALL").First(truth => truth.TargetSource == TargetSource.Worklog).Key;

        // The logged time of the first one appears; the logged time of the second one is taken away again.
        _factory.Source.WithTimeSpent("SMALL", estimateOnly, 777, watermark.AddDays(1));
        _factory.Source.WithTimeSpent("SMALL", worklog, null, watermark.AddDays(1));
        await world.StartSyncAcceptedAsync("incremental");

        var issues = (await StoredIssuesAsync(world.ProjectId)).ToDictionary(issue => issue.ExternalKey);
        (issues[estimateOnly].TargetMinutes, issues[estimateOnly].TargetSource).ShouldBe((777, TargetSource.Worklog));
        issues[estimateOnly].IsEligible.ShouldBeTrue();

        var fallen = issues[worklog];
        fallen.TargetSource.ShouldBe(fallen.OriginalEstimateMinutes is null ? null : TargetSource.Estimate);
        fallen.TargetMinutes.ShouldBe(fallen.OriginalEstimateMinutes);
    }

    [DockerFact]
    public async Task AnIssueWithNeitherTimeNorEstimate_IsNotUsable_AndTheReasonIsNoTarget()
    {
        var world = await ImportedAsync("SMALL");
        var watermark = (await ProjectAsync(world.ProjectId)).SyncWatermark!.Value;
        var key = Truth.Eligible("SMALL")[0].Key;

        _factory.Source.WithTimeSpent("SMALL", key, null, watermark.AddDays(1));
        _factory.Source.WithEstimate("SMALL", key, null, watermark.AddDays(1));
        await world.StartSyncAcceptedAsync("incremental");

        var issue = (await StoredIssuesAsync(world.ProjectId)).Single(stored => stored.ExternalKey == key);
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoTarget);
        issue.TargetMinutes.ShouldBeNull();
        issue.TargetSource.ShouldBeNull();
    }

    [DockerFact]
    public async Task ADoneIssueWithoutACompletionDate_IsNotUsable_AndTheReasonIsNoCompletedAt()
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");
        var key = Truth.Eligible("SMALL")[0].Key;
        _factory.Source.Replace("SMALL", key, issue => issue with { CompletedAt = null });

        await world.StartSyncAcceptedAsync("full");

        var issue = (await StoredIssuesAsync(world.ProjectId)).Single(stored => stored.ExternalKey == key);
        issue.IsDone.ShouldBeTrue();
        issue.CompletedAt.ShouldBeNull();
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoCompletedAt);

        using var quality = await world.GetJsonAsync("/data-quality");
        var noCompletedAt = quality.RootElement.GetProperty("noCompletedAt");
        noCompletedAt.GetProperty("count").GetInt32().ShouldBe(1);
        noCompletedAt.GetProperty("beforeCreatedCount").GetInt32().ShouldBe(0);
    }

    [DockerFact]
    public async Task ACompletionDateEarlierThanTheCreation_IsCountedSeparately()
    {
        _factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");
        var key = Truth.Eligible("SMALL")[0].Key;
        _factory.Source.Replace("SMALL", key, issue => issue with { CompletedAt = null, CompletionBeforeCreated = true });

        await world.StartSyncAcceptedAsync("full");

        var issue = (await StoredIssuesAsync(world.ProjectId)).Single(stored => stored.ExternalKey == key);
        issue.CompletionBeforeCreated.ShouldBeTrue();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoCompletedAt);

        using var quality = await world.GetJsonAsync("/data-quality");
        var noCompletedAt = quality.RootElement.GetProperty("noCompletedAt");
        noCompletedAt.GetProperty("count").GetInt32().ShouldBe(1);
        noCompletedAt.GetProperty("beforeCreatedCount").GetInt32().ShouldBe(1);
    }

    // ---- 6. complexity mapping ------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ChangingTheComplexityMapping_RecomputesTheComplexity_AndNotTheTarget()
    {
        var world = await ImportedAsync();
        var before = await StoredIssuesAsync(world.ProjectId);
        var projectBefore = await ProjectAsync(world.ProjectId);
        _factory.Adapter.ResetCounts();

        // Nobody can change the mapping through the API yet (plan 09): do what that use case will do.
        var mapping = ComplexityMapping.Create(ComplexitySource.Manual, DateTimeOffset.UtcNow, [new ComplexityRule(0, 99999.99m, 7)]);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var requester = scope.ServiceProvider.GetRequiredService<Planner.Application.Features.Sync.IRecomputeRequester>();
            var changed = await unitOfWork.ExecuteAsync(
                async token =>
                {
                    var project = await projects.GetAsync(world.ProjectId, token) ?? throw new InvalidOperationException("no project");
                    project.ChangeComplexityMapping(mapping, DateTimeOffset.UtcNow);
                    unitOfWork.OnCommitted(next => requester.RequestAsync(world.ProjectId, next));
                    return Result.Success(Unit.Value);
                },
                Ct);
            changed.IsSuccess.ShouldBeTrue();
        }

        _factory.Adapter.Calls.ShouldBe(0, "a recomputation never talks to the tracker");
        var projectAfter = await ProjectAsync(world.ProjectId);
        projectAfter.ComplexityMappingVersion.ShouldBe(projectBefore.ComplexityMappingVersion + 1);

        var run = await world.LastRunAsync(_factory);
        run.Kind.ShouldBe(SyncKind.Recompute);
        run.Status.ShouldBe(SyncStatus.Succeeded);

        var after = await StoredIssuesAsync(world.ProjectId);
        after.Count.ShouldBe(before.Count);
        foreach (var issue in after)
        {
            var features = issue.Features!;
            features.ComplexityMappingVersion.ShouldBe(projectAfter.ComplexityMappingVersion, issue.ExternalKey);
            features.Complexity.ShouldBe(features.StoryPoints is null ? null : 7, issue.ExternalKey);
        }

        // The target time, eligibility and the story points of the snapshot are what they were.
        Checksum(after).ShouldBe(Checksum(before));
        after.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => issue.Features!.StoryPoints)
            .ShouldBe(before.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => issue.Features!.StoryPoints));
    }
}
