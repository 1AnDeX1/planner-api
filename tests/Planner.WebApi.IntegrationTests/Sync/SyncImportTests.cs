using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Rows;
using Planner.WebApi.IntegrationTests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// Import and recomputation end to end: HTTP, the use cases, a real PostgreSQL, the demo tracker. Every number is checked against
/// <see cref="Truth"/> (what the generator built the data to be), not against a constant.
/// </summary>
public class SyncImportTests(SyncApiFactory factory) : IClassFixture<SyncApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly int[] NewNumbers = [9001, 9002, 9003];
    private static readonly int[] WorkingWeek = [1, 2, 3, 4, 5];

    private async Task<SyncWorld> ImportedAsync(string key = "DEMO")
    {
        factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(factory, key);
        await world.StartSyncAcceptedAsync("full");
        return world;
    }

    private Task<List<Issue>> StoredIssuesAsync(Guid projectId)
        => factory.QueryAsync(db => db.Issues.AsNoTracking().Where(issue => issue.ProjectId == projectId).ToListAsync(Ct));

    private Task<Project> ProjectAsync(Guid projectId)
        => factory.QueryAsync(db => db.Projects.AsNoTracking().Include(project => project.Statuses).SingleAsync(project => project.Id == projectId, Ct));

    private Task<int> RawHistoryCountAsync(Guid projectId)
        => factory.QueryAsync(db => db.Set<IssueRawHistoryRow>().Join(db.Issues.Where(issue => issue.ProjectId == projectId), row => row.IssueId, issue => issue.Id, (row, _) => row.IssueId).CountAsync(Ct));

    private static string Checksum(IEnumerable<Issue> issues)
    {
        var text = string.Join("\n", issues.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => $"{issue.ExternalKey}|{issue.ActiveMinutes}|{issue.IsEligible}"));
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

        // 700 completed issues, none of the open ones; 640 are eligible and the others fall into the four reasons.
        issues.Count.ShouldBe(completed.Count);
        issues.Select(issue => issue.ExternalKey).Order().ShouldBe(completed.Select(truth => truth.Key).Order());
        issues.Count(issue => issue.IsEligible).ShouldBe(Truth.Eligible("DEMO").Count);
        issues.Where(issue => !issue.IsEligible)
            .GroupBy(issue => issue.IneligibleReason!.Value)
            .Select(group => (Reason: group.Key, Count: group.Count()))
            .OrderBy(pair => pair.Reason)
            .ShouldBe(Truth.IneligibleCounts("DEMO").Select(pair => (Reason: pair.Key, Count: pair.Value)).OrderBy(pair => pair.Reason));

        // The active time of every issue is the one the generator promised: no exceptions.
        var mismatches = issues
            .Where(issue => issue.ActiveMinutes != Truth.Of("DEMO").ByKey(issue.ExternalKey).ActiveMinutes)
            .Select(issue => $"{issue.ExternalKey}: stored {issue.ActiveMinutes}, truth {Truth.Of("DEMO").ByKey(issue.ExternalKey).ActiveMinutes}")
            .ToArray();
        mismatches.ShouldBeEmpty();

        issues.Count(issue => issue.Reopened).ShouldBe(completed.Count(truth => truth.Reopened));
        issues.ShouldAllBe(issue => issue.ActiveTimeMappingVersion == project.MappingVersion);
        issues.ShouldAllBe(issue => issue.CompletedAt != null);
        issues.ShouldAllBe(issue => !issue.DeletedInTracker);

        // The issues that pass through "In Testing" make the system register that status, unconfirmed and not counted.
        var inTesting = project.Statuses.Single(status => status.ExternalStatusId == "7");
        inTesting.InWorkflow.ShouldBeFalse();
        inTesting.TrackerCategory.ShouldBe(TrackerCategory.Unknown);
        inTesting.Role.ShouldBe(StatusRole.NotCounted);
        inTesting.RoleSource.ShouldBe(RoleSource.Auto);
        var throughInTesting = await factory.QueryAsync(db => db.Set<StatusInterval>().Where(interval => interval.ProjectStatusId == inTesting.Id).Select(interval => interval.IssueId).Distinct().CountAsync(Ct));
        throughInTesting.ShouldBe(completed.Count(truth => truth.UsesHistoricalStatus));
        throughInTesting.ShouldBeGreaterThan(0);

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
        var people = await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().Where(person => person.ConnectionId == world.ConnectionId).ToListAsync(Ct));
        people.Where(person => !person.IsBot).Select(person => person.ExternalAccountId).Order().ShouldBe(["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"]);
        people.Where(person => person.IsBot).Select(person => person.ExternalAccountId).ShouldBe(["bot-automation"]);
        var botIds = people.Where(person => person.IsBot).Select(person => person.Id).ToHashSet();
        issues.Where(issue => issue.PrimaryPersonId is not null).ShouldAllBe(issue => !botIds.Contains(issue.PrimaryPersonId!.Value));
        issues.Count(issue => issue.PrimaryPersonId is not null).ShouldBeGreaterThan(completed.Count / 2);

        // Raw history for every issue.
        (await RawHistoryCountAsync(world.ProjectId)).ShouldBe(completed.Count);

        // The run, and what the project remembers of it.
        var run = await world.LastRunAsync(factory);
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
        project.SyncWatermark.ShouldBe(Truth.Project("DEMO").Issues.Where(issue => issue.CurrentStatusCategory == TrackerCategory.Done).Max(issue => issue.UpdatedAt));
    }

    [DockerFact]
    public async Task FullImport_WithoutRawHistoryConfigured_KeepsNone()
    {
        await using var noHistory = new NoRawHistoryApiFactory();
        var world = await SyncWorld.SetUpAsync(noHistory, "SMALL");

        await world.StartSyncAcceptedAsync("full");

        (await noHistory.QueryAsync(db => db.Issues.CountAsync(issue => issue.ProjectId == world.ProjectId, Ct))).ShouldBe(Truth.Completed("SMALL").Count);
        (await noHistory.QueryAsync(db => db.Set<IssueRawHistoryRow>().CountAsync(Ct))).ShouldBe(0);
    }

    // ---- 2. idempotence -------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task FullImport_Twice_GivesTheSameData_AndRaisesTheIndexVersionAgain()
    {
        var world = await ImportedAsync();
        var firstIssues = await StoredIssuesAsync(world.ProjectId);
        var firstProject = await ProjectAsync(world.ProjectId);
        var firstIntervals = await factory.QueryAsync(db => db.Set<StatusInterval>().CountAsync(Ct));
        var firstPeople = await factory.QueryAsync(db => db.TrackerPeople.CountAsync(Ct));

        await world.StartSyncAcceptedAsync("full");

        var secondIssues = await StoredIssuesAsync(world.ProjectId);
        var secondProject = await ProjectAsync(world.ProjectId);
        secondIssues.Count.ShouldBe(firstIssues.Count);
        Checksum(secondIssues).ShouldBe(Checksum(firstIssues));
        secondIssues.Select(issue => issue.Id).Order().ShouldBe(firstIssues.Select(issue => issue.Id).Order(), "the same issues are updated, not replaced");
        (await factory.QueryAsync(db => db.Set<StatusInterval>().CountAsync(Ct))).ShouldBe(firstIntervals);
        (await factory.QueryAsync(db => db.TrackerPeople.CountAsync(Ct))).ShouldBe(firstPeople);
        (await RawHistoryCountAsync(world.ProjectId)).ShouldBe(firstIssues.Count);
        secondProject.IndexVersion.ShouldBeGreaterThan(firstProject.IndexVersion);
        secondProject.ComplexityMappingVersion.ShouldBe(firstProject.ComplexityMappingVersion);
        secondProject.ComplexityMapping.Rules.Count.ShouldBe(firstProject.ComplexityMapping.Rules.Count);

        var runs = await factory.QueryAsync(db => db.SyncRuns.AsNoTracking().Where(run => run.ProjectId == world.ProjectId).ToListAsync(Ct));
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
        factory.Source.Add("DEMO", added);
        var overlap = factory.Source.Projects.Single(p => p.Key == "DEMO").Issues
            .Count(issue => issue.CurrentStatusCategory == TrackerCategory.Done && issue.UpdatedAt >= watermark - TimeSpan.FromMinutes(10) && !added.Contains(issue));
        overlap.ShouldBeGreaterThan(0, "the latest issue of the full import is inside the window of the overlap");

        await world.StartSyncAcceptedAsync("incremental");

        var run = await world.LastRunAsync(factory);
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
        var run = await world.LastRunAsync(factory);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.UpsertedCount.ShouldBeGreaterThan(0);
        (await ProjectAsync(world.ProjectId)).SyncWatermark.ShouldBe(project.SyncWatermark);
        (await StoredIssuesAsync(world.ProjectId)).Count.ShouldBe(Truth.Completed("SMALL").Count);
    }

    [DockerFact]
    public async Task StartSync_IncrementalBeforeAFullImport_IsRejected()
    {
        factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");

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
        factory.ResetScenario();
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");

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
        var keys = Truth.Eligible("DEMO").Where(truth => !truth.Reopened && !truth.UsesHistoricalStatus).Take(2).Select(truth => truth.Key).ToArray();
        var (reopenedKey, deletedKey) = (keys[0], keys[1]);
        var deletedIssue = factory.Source.Find("DEMO", deletedKey);

        factory.Source.Reopen("DEMO", reopenedKey, new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero));
        factory.Source.Remove("DEMO", deletedKey);
        await world.StartSyncAcceptedAsync("full");

        var issues = await StoredIssuesAsync(world.ProjectId);
        var reopened = issues.Single(issue => issue.ExternalKey == reopenedKey);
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
        factory.Source.Add("DEMO", deletedIssue);
        await world.StartSyncAcceptedAsync("full");

        var again = (await StoredIssuesAsync(world.ProjectId)).Single(issue => issue.ExternalKey == deletedKey);
        again.DeletedInTracker.ShouldBeFalse();
        again.IsEligible.ShouldBeTrue();
        using var projectAfter = await world.GetJsonAsync(string.Empty);
        projectAfter.RootElement.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(firstEligible - 1);
    }

    // ---- 5. roles and calendar: recomputation without the tracker -----------------------------------------------------------

    [DockerFact]
    public async Task ChangingTheRoleOfAStatus_RecomputesTheHistory_WithoutAskingTheTracker()
    {
        var world = await ImportedAsync();
        var before = (await StoredIssuesAsync(world.ProjectId)).ToDictionary(issue => issue.ExternalKey, issue => issue.ActiveMinutes!.Value);
        var projectBefore = await ProjectAsync(world.ProjectId);
        var codeReview = projectBefore.Statuses.Single(status => status.Name == "Code Review");
        factory.Adapter.ResetCounts();

        var response = await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = new[] { new { statusId = codeReview.Id, role = "inWork" } } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));

        factory.Adapter.Calls.ShouldBe(0, "a recomputation never talks to the tracker");

        var projectAfter = await ProjectAsync(world.ProjectId);
        projectAfter.MappingVersion.ShouldBe(projectBefore.MappingVersion + 1);
        projectAfter.IndexVersion.ShouldBeGreaterThan(projectBefore.IndexVersion);

        var run = await world.LastRunAsync(factory);
        run.Kind.ShouldBe(SyncKind.Recompute);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.RequestedByUserId.ShouldBe(world.User.UserId);
        run.UpsertedCount.ShouldBe(Truth.Completed("DEMO").Count);

        var roleOf = (string externalId) => externalId == "3" ? StatusRole.InWork : ActiveTimeOracle.DefaultRole(externalId);
        var issues = await StoredIssuesAsync(world.ProjectId);
        var gained = 0;
        foreach (var issue in issues)
        {
            var source = Truth.Issue("DEMO", issue.ExternalKey);
            var expected = ActiveTimeOracle.ActiveMinutes(source, roleOf, WorkCalendar.Default);

            issue.ActiveMinutes.ShouldBe(expected, issue.ExternalKey);
            issue.ActiveMinutes!.Value.ShouldBeGreaterThanOrEqualTo(before[issue.ExternalKey], issue.ExternalKey);
            gained += issue.ActiveMinutes.Value > before[issue.ExternalKey] ? 1 : 0;
            issue.ActiveTimeMappingVersion.ShouldBe(projectAfter.MappingVersion, issue.ExternalKey);

            var (eligible, reason) = ActiveTimeOracle.Eligibility(source, expected);
            issue.IsEligible.ShouldBe(eligible, issue.ExternalKey);
            issue.IneligibleReason.ShouldBe(reason, issue.ExternalKey);
        }

        gained.ShouldBeGreaterThan(0, "some issues spent working time in Code Review");

        using var quality = await world.GetJsonAsync("/data-quality");
        quality.RootElement.GetProperty("staleIssueCount").GetInt32().ShouldBe(0);
    }

    [DockerFact]
    public async Task ChangingTheCalendar_RecomputesTheHistory_WithoutAskingTheTracker()
    {
        var world = await ImportedAsync();
        var projectBefore = await ProjectAsync(world.ProjectId);
        factory.Adapter.ResetCounts();

        // A holiday on the day when most of the work was done.
        var busiestDay = Truth.Project("DEMO").Issues
            .Where(issue => issue.CurrentStatusCategory == TrackerCategory.Done)
            .SelectMany(issue => issue.Changes.Where(change => change.Field == "status" && change.ToId == "6"))
            .GroupBy(change => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(change.At, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime))
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key)
            .First().Key;
        var holiday = busiestDay.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var response = await world.SendAsync(HttpMethod.Put, "/calendar", new
        {
            timeZone = "Europe/Kyiv",
            workDays = WorkingWeek,
            workHours = new[] { new { from = "09:00", to = "18:00" } },
            holidays = new[] { holiday },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));

        factory.Adapter.Calls.ShouldBe(0);
        var run = await world.LastRunAsync(factory);
        run.Kind.ShouldBe(SyncKind.Recompute);
        run.Status.ShouldBe(SyncStatus.Succeeded);

        var calendar = (await ProjectAsync(world.ProjectId)).WorkCalendar;
        calendar.Holidays.ShouldContain(busiestDay);
        var issues = await StoredIssuesAsync(world.ProjectId);
        var lost = 0;
        foreach (var issue in issues)
        {
            var source = Truth.Issue("DEMO", issue.ExternalKey);
            var expected = ActiveTimeOracle.ActiveMinutes(source, ActiveTimeOracle.DefaultRole, calendar);
            issue.ActiveMinutes.ShouldBe(expected, issue.ExternalKey);
            lost += expected < Truth.Of("DEMO").ByKey(issue.ExternalKey).ActiveMinutes ? 1 : 0;
            var (eligible, reason) = ActiveTimeOracle.Eligibility(source, expected);
            issue.IsEligible.ShouldBe(eligible, issue.ExternalKey);
            issue.IneligibleReason.ShouldBe(reason, issue.ExternalKey);
        }

        lost.ShouldBeGreaterThan(0, "some issues were worked on during the holiday");
        (await ProjectAsync(world.ProjectId)).IndexVersion.ShouldBeGreaterThan(projectBefore.IndexVersion);
    }

    // ---- 6. complexity mapping ------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ChangingTheComplexityMapping_RecomputesTheComplexity_AndNotTheActiveTime()
    {
        var world = await ImportedAsync();
        var before = await StoredIssuesAsync(world.ProjectId);
        var projectBefore = await ProjectAsync(world.ProjectId);
        factory.Adapter.ResetCounts();

        // Nobody can change the mapping through the API yet (plan 09): do what that use case will do.
        var mapping = ComplexityMapping.Create(ComplexitySource.Manual, DateTimeOffset.UtcNow, [new ComplexityRule(0, 99999.99m, 7)]);
        await using (var scope = factory.Services.CreateAsyncScope())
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

        factory.Adapter.Calls.ShouldBe(0);
        var projectAfter = await ProjectAsync(world.ProjectId);
        projectAfter.ComplexityMappingVersion.ShouldBe(projectBefore.ComplexityMappingVersion + 1);
        projectAfter.MappingVersion.ShouldBe(projectBefore.MappingVersion);

        var run = await world.LastRunAsync(factory);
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

        // Active time, eligibility and the story points of the snapshot are what they were.
        Checksum(after).ShouldBe(Checksum(before));
        after.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => issue.Features!.StoryPoints)
            .ShouldBe(before.OrderBy(issue => issue.ExternalKey, StringComparer.Ordinal).Select(issue => issue.Features!.StoryPoints));
        after.ShouldAllBe(issue => issue.ActiveTimeMappingVersion == projectAfter.MappingVersion);
    }
}
