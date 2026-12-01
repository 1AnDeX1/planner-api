using System.Net;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Issues;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>
/// Plan 10, test 7: the loop from a forecast to the real time of an issue, end to end on the imported DEMO project. The real time is
/// compared with what the database holds for the issue and, where the generator knows it, with <see cref="Truth"/>, never with the code
/// that fills it.
/// </summary>
[Collection(FeedbackTestGroup.Name)]
[Trait("UC", "UC-04")]
public class ForecastFeedbackApiTests
{
    private readonly FeedbackFixture _fixture;

    public ForecastFeedbackApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- a, b: an open issue, then completed and imported ---------------------------------------------------------------

    [DockerFact]
    public async Task OpenIssue_IsLinkedByKey_ThenCompleted_TheNextImportFillsThePlanActualComparison()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.OpenKeys()[0];
        var id = await w.CreateForecastIdAsync(w.Lead);

        // (a) The tracker knows the issue, the history does not: only the key is kept, there is no fact.
        var calls = _fixture.Factory.Adapter.Calls;
        using (var linked = await w.LinkOkAsync(w.Lead, id, key.ToLowerInvariant()))
        {
            linked.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
            linked.RootElement.IsNullOrMissing("linkedIssue").ShouldBeTrue();
            linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        }

        _fixture.Factory.Adapter.Calls.ShouldBe(calls + 1, "one call to the tracker, to see that the issue exists");
        (await w.StoredLinkAsync(id)).ShouldBe((null, key, null, null));

        // (b) The issue is completed in the tracker and imported.
        _fixture.Factory.Source.WithTimeSpent("DEMO", key, 240, FeedbackWorld.CompletedAt);
        _fixture.Factory.Source.Complete("DEMO", key, FeedbackWorld.CompletedAt);
        await w.IncrementalAsync();

        var issue = await w.IssueAsync(key);
        issue.IsEligible.ShouldBeTrue("the scenario needs a usable issue");
        issue.CompletedAt.ShouldNotBeNull();
        issue.TargetSource.ShouldBe(TargetSource.Worklog);
        var actual = issue.TargetMinutes!.Value;
        actual.ShouldBe(240);

        using var read = await w.GetForecastAsync(w.Lead, id);
        var root = read.RootElement;
        var p15 = root.GetProperty("p15Minutes").GetInt32();
        var p50 = root.GetProperty("p50Minutes").GetInt32();
        var p85 = root.GetProperty("p85Minutes").GetInt32();

        var linkedIssue = root.GetProperty("linkedIssue");
        linkedIssue.GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        linkedIssue.GetProperty("key").GetString().ShouldBe(key);
        linkedIssue.GetProperty("url").GetString().ShouldEndWith($"/browse/{key}");

        root.GetProperty("actualStatus").GetString().ShouldBe("available");
        var fact = root.GetProperty("actual");
        fact.GetProperty("effortMinutes").GetInt32().ShouldBe(actual);
        fact.TryGetProperty("source", out _).ShouldBeFalse("the fact always comes from the worklog: there is nothing to choose");
        fact.GetProperty("filledAt").GetDateTimeOffset().ShouldBeGreaterThan(FeedbackWorld.CompletedAt.AddYears(-1));
        fact.GetProperty("withinRange").GetBoolean().ShouldBe(p15 <= actual && actual <= p85);
        fact.GetProperty("actualToP50").GetDouble().ShouldBe((double)actual / p50, 1e-9);
        fact.GetProperty("actualToUserEstimate").GetDouble().ShouldBe((double)actual / 300, 1e-9);

        var stored = await w.StoredLinkAsync(id);
        stored.LinkedIssueId.ShouldBe(issue.Id);
        stored.Actual.ShouldBe(actual);

        // The list shows the same.
        using var list = await w.GetJsonAsync(w.Lead, w.ForecastsUrl());
        var item = list.RootElement.GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("id").GetGuid() == id);
        item.GetProperty("actualEffortMinutes").GetInt32().ShouldBe(actual);
        item.GetProperty("actualStatus").GetString().ShouldBe("available");
        item.GetProperty("withinRange").GetBoolean().ShouldBe(p15 <= actual && actual <= p85);
        item.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
    }

    [DockerFact]
    public async Task ASyncThatChangesNothing_LeavesTheFactAndItsTimestampAlone()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.PlainCompletedKeys()[0];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, key))
        {
        }

        var before = await w.StoredLinkAsync(id);
        before.Actual.ShouldNotBeNull();

        await w.IncrementalAsync();
        await w.FullAsync();

        (await w.StoredLinkAsync(id)).ShouldBe(before, "the value did not change, so the row must not either");
    }

    // ---- c: already completed ----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task CompletedUsableIssue_GivesTheFactAtOnce_WithoutAskingTheTracker()
    {
        var w = await _fixture.NewWorldAsync();
        var truth = Truth.Eligible("DEMO").First(t => t.TargetSource == TargetSource.Worklog);
        var id = await w.CreateForecastIdAsync(w.Lead);
        var calls = _fixture.Factory.Adapter.Calls;

        using var linked = await w.LinkOkAsync(w.Lead, id, truth.Key);

        _fixture.Factory.Adapter.Calls.ShouldBe(calls, "the issue is in the history: the tracker need not be asked");
        var root = linked.RootElement;
        var issue = await w.IssueAsync(truth.Key);
        root.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        var actual = root.GetProperty("actual").GetProperty("effortMinutes").GetInt32();
        actual.ShouldBe(issue.TargetMinutes!.Value);
        actual.ShouldBe(truth.TargetMinutes!.Value, "the generator built the issue to have this logged time");
        var p15 = root.GetProperty("p15Minutes").GetInt32();
        var p85 = root.GetProperty("p85Minutes").GetInt32();
        root.GetProperty("actual").GetProperty("withinRange").GetBoolean().ShouldBe(p15 <= actual && actual <= p85);
    }

    [DockerFact]
    public async Task IssueThatIsNotUsable_IsLinked_ButGivesNoFact()
    {
        var w = await _fixture.NewWorldAsync();
        var excluded = Truth.Completed("DEMO").First(t => t.Category != Planner.Infrastructure.Trackers.Fake.Data.FakeIssueCategory.Eligible);
        var id = await w.CreateForecastIdAsync(w.Lead);

        using var linked = await w.LinkOkAsync(w.Lead, id, excluded.Key);

        var issue = await w.IssueAsync(excluded.Key);
        issue.IsEligible.ShouldBeFalse();
        linked.RootElement.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        linked.RootElement.GetProperty("actualStatus").GetString().ShouldBe("unavailable");
        linked.RootElement.GetProperty("actualUnavailableReason").GetString().ShouldBeOneOf("notUsable", "noWorklog");
    }

    [DockerFact]
    public async Task CompletedUsableIssueWithoutAWorklog_IsLinked_ButItsEstimateIsNeverTheFact()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.EstimateOnlyCompletedKeys()[0];
        var id = await w.CreateForecastIdAsync(w.Lead);

        using var linked = await w.LinkOkAsync(w.Lead, id, key);

        var issue = await w.IssueAsync(key);
        issue.IsEligible.ShouldBeTrue("an estimate-only issue is usable for the history");
        issue.TargetSource.ShouldBe(TargetSource.Estimate);
        linked.RootElement.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        linked.RootElement.GetProperty("actualStatus").GetString().ShouldBe("unavailable");
        linked.RootElement.GetProperty("actualUnavailableReason").GetString().ShouldBe("noWorklog");
        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();

        // A later sync does not invent one either.
        await w.IncrementalAsync();
        await w.FullAsync();
        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();
    }

    [DockerFact]
    public async Task AWorklogThatAppearsLater_FillsTheFact_AndOneThatDisappears_TakesItBack()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.EstimateOnlyCompletedKeys()[1];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, key))
        {
        }

        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();

        _fixture.Factory.Source.WithTimeSpent("DEMO", key, 555, FeedbackWorld.CompletedAt);
        await w.IncrementalAsync();
        (await w.StoredLinkAsync(id)).Actual.ShouldBe(555);
        using (var read = await w.GetForecastAsync(w.Lead, id))
        {
            read.RootElement.GetProperty("actualStatus").GetString().ShouldBe("available");
        }

        _fixture.Factory.Source.WithTimeSpent("DEMO", key, null, FeedbackWorld.CompletedAt.AddDays(1));
        await w.IncrementalAsync();
        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();
        using var after = await w.GetForecastAsync(w.Lead, id);
        after.RootElement.GetProperty("actualStatus").GetString().ShouldBe("unavailable");
        after.RootElement.GetProperty("actualUnavailableReason").GetString().ShouldBe("noWorklog");
    }

    // ---- d: an issue only the tracker knows ----------------------------------------------------------------------------

    [DockerFact]
    public async Task NewIssueOfTheTracker_IsLinkedByKey_AndFoundByTheNextImport()
    {
        var w = await _fixture.NewWorldAsync();
        _fixture.Factory.Source.Add("DEMO", MutableFakeDataSource.Completed("DEMO", 9001, FeedbackWorld.CompletedAt, timeSpentMinutes: 200));
        var id = await w.CreateForecastIdAsync(w.Lead);

        using (var linked = await w.LinkOkAsync(w.Lead, id, "DEMO-9001"))
        {
            linked.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe("DEMO-9001");
            linked.RootElement.IsNullOrMissing("linkedIssue").ShouldBeTrue();
            linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        }

        (await w.StoredLinkAsync(id)).LinkedIssueId.ShouldBeNull();

        await w.IncrementalAsync();

        var issue = await w.IssueAsync("DEMO-9001");
        issue.IsEligible.ShouldBeTrue("the scenario needs a usable issue");
        var stored = await w.StoredLinkAsync(id);
        stored.LinkedIssueId.ShouldBe(issue.Id);
        stored.Actual.ShouldBe(issue.TargetMinutes);
        stored.Actual.ShouldBe(200);
        using var read = await w.GetForecastAsync(w.Lead, id);
        read.RootElement.GetProperty("linkedIssue").GetProperty("key").GetString().ShouldBe("DEMO-9001");
        read.RootElement.GetProperty("actual").GetProperty("effortMinutes").GetInt32().ShouldBe(issue.TargetMinutes!.Value);
    }

    // ---- f: reopened ---------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ReopenedIssue_TakesTheFactBack_ButTheLinkStays()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.PlainCompletedKeys()[1];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (var linked = await w.LinkOkAsync(w.Lead, id, key))
        {
            linked.RootElement.IsNullOrMissing("actual").ShouldBeFalse();
        }

        _fixture.Factory.Source.Reopen("DEMO", key, FeedbackWorld.CompletedAt);
        await w.FullAsync();

        var issue = await w.IssueAsync(key);
        issue.CompletedAt.ShouldBeNull("the full import saw the reopening");
        var stored = await w.StoredLinkAsync(id);
        stored.Actual.ShouldBeNull();
        stored.FilledAt.ShouldBeNull();
        stored.LinkedIssueId.ShouldBe(issue.Id);
        using var read = await w.GetForecastAsync(w.Lead, id);
        read.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        read.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
        read.RootElement.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
    }

    [DockerFact]
    public async Task IssueDeletedInTheTracker_TakesTheFactBack()
    {
        var w = await _fixture.NewWorldAsync();
        var key = FeedbackWorld.PlainCompletedKeys()[2];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, key))
        {
        }

        _fixture.Factory.Source.Remove("DEMO", key);
        await w.FullAsync();

        (await w.IssueAsync(key)).DeletedInTracker.ShouldBeTrue();
        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();
    }

    // ---- g: wrong keys -------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Link_KeyTheTrackerDoesNotKnow_IsRejected_AndNothingIsStored()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, "DEMO-99999999")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "not_found");

        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
    }

    [DockerFact]
    public async Task Link_KeyOfAnotherProject_IsWrongProject_AndTheTrackerIsNotAsked()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);
        var calls = _fixture.Factory.Adapter.Calls;

        await (await w.LinkAsync(w.Lead, id, "SMALL-1")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "wrong_project");

        _fixture.Factory.Adapter.Calls.ShouldBe(calls);
    }

    [DockerTheory]
    [InlineData("garbage")]
    [InlineData("DEMO-")]
    [InlineData("DEMO-1-2")]
    [InlineData("1DEMO-5")]
    public async Task Link_BadlyFormedKey_IsRejected(string key)
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, key)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "invalid_format");
    }

    [DockerFact]
    public async Task Link_MissingKey_IsRequired()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, null)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "required");
    }

    // ---- who, and what is final -----------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Link_OfSomebodyElsesForecast_IsNotFound_ATeamLeadIncluded_AndAStrangerSeesNoProject()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var id = await w.CreateForecastIdAsync(developer);
        var key = FeedbackWorld.PlainCompletedKeys()[3];
        var stranger = await w.World.Client.RegisterAsync();

        await (await w.LinkAsync(w.Lead, id, key)).AssertProblemAsync(HttpStatusCode.NotFound, "forecast.not_found");
        await (await w.UnlinkAsync(w.Lead, id)).AssertProblemAsync(HttpStatusCode.NotFound, "forecast.not_found");
        await (await w.LinkAsync(stranger, id, key)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");

        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
    }

    [DockerFact]
    public async Task Link_Unauthenticated_IsUnauthorized()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        var response = await w.LinkAsync(null, id, "DEMO-1");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task ForecastWithAFact_CannotBeLinkedAgainOrUnlinked()
    {
        var w = await _fixture.NewWorldAsync();
        var keys = FeedbackWorld.PlainCompletedKeys();
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, keys[4]))
        {
        }

        var before = await w.StoredLinkAsync(id);

        await (await w.LinkAsync(w.Lead, id, keys[5])).AssertProblemAsync(HttpStatusCode.Conflict, "forecast.already_resolved");
        await (await w.UnlinkAsync(w.Lead, id)).AssertProblemAsync(HttpStatusCode.Conflict, "forecast.already_resolved");

        (await w.StoredLinkAsync(id)).ShouldBe(before);
    }

    [DockerFact]
    public async Task LinkAgain_ToAnotherIssue_ReplacesTheLink_UntilThereIsAFact()
    {
        var w = await _fixture.NewWorldAsync();
        var open = FeedbackWorld.OpenKeys();
        var id = await w.CreateForecastIdAsync(w.Lead);

        using (await w.LinkOkAsync(w.Lead, id, open[1]))
        {
        }

        using var second = await w.LinkOkAsync(w.Lead, id, open[2]);

        second.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe(open[2]);
        (await w.StoredLinkAsync(id)).LinkedKey.ShouldBe(open[2]);
    }

    [DockerFact]
    public async Task Unlink_RemovesTheLink_AndANotLinkedForecastIsReturnedAsItIs()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, FeedbackWorld.OpenKeys()[3]))
        {
        }

        using var unlinked = await (await w.UnlinkAsync(w.Lead, id)).ExpectAsync(HttpStatusCode.OK);
        using var again = await (await w.UnlinkAsync(w.Lead, id)).ExpectAsync(HttpStatusCode.OK);

        unlinked.RootElement.IsNullOrMissing("linkedExternalKey").ShouldBeTrue();
        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
        again.RootElement.GetRawText().ShouldBe(unlinked.RootElement.GetRawText());
    }

    [DockerFact]
    public async Task TrackerThatIsDown_ReportsTheErrorAndSavesNothing()
    {
        var w = await _fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);
        _fixture.Factory.Source.Add("DEMO", MutableFakeDataSource.Completed("DEMO", 9002, FeedbackWorld.CompletedAt));

        // The connection of the project now points at a host that is down.
        await _fixture.Factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE planner.tracker_connection SET base_url = 'https://down.fake.local' WHERE id = {w.World.ConnectionId}", Ct);
            return 0;
        });

        var response = await w.LinkAsync(w.Lead, id, "DEMO-9002");

        await response.AssertProblemAsync(HttpStatusCode.BadGateway, "tracker.unavailable");
        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
    }
}
