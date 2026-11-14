using System.Net;
using Microsoft.EntityFrameworkCore;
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
public class ForecastFeedbackApiTests(FeedbackFixture fixture)
{
    private static readonly int[] WorkingWeek = [1, 2, 3, 4, 5];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- a, b: an open issue, then completed and imported ---------------------------------------------------------------

    [DockerFact]
    public async Task OpenIssue_IsLinkedByKey_ThenCompleted_TheNextImportFillsThePlanActualComparison()
    {
        var w = await fixture.NewWorldAsync();
        var key = FeedbackWorld.OpenKeys()[0];
        var id = await w.CreateForecastIdAsync(w.Lead);

        // (a) The tracker knows the issue, the history does not: only the key is kept, there is no fact.
        var calls = fixture.Factory.Adapter.Calls;
        using (var linked = await w.LinkOkAsync(w.Lead, id, key.ToLowerInvariant()))
        {
            linked.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
            linked.RootElement.IsNullOrMissing("linkedIssue").ShouldBeTrue();
            linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
        }

        fixture.Factory.Adapter.Calls.ShouldBe(calls + 1, "one call to the tracker, to see that the issue exists");
        (await w.StoredLinkAsync(id)).ShouldBe((null, key, null, null));

        // (b) The issue is completed in the tracker and imported.
        fixture.Factory.Source.Complete("DEMO", key, FeedbackWorld.CompletedAt);
        await w.IncrementalAsync();

        var issue = await w.IssueAsync(key);
        issue.IsEligible.ShouldBeTrue("the scenario needs a usable issue");
        issue.CompletedAt.ShouldNotBeNull();
        var actual = issue.ActiveMinutes!.Value;

        using var read = await w.GetForecastAsync(w.Lead, id);
        var root = read.RootElement;
        var p15 = root.GetProperty("p15Minutes").GetInt32();
        var p50 = root.GetProperty("p50Minutes").GetInt32();
        var p85 = root.GetProperty("p85Minutes").GetInt32();

        var linkedIssue = root.GetProperty("linkedIssue");
        linkedIssue.GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        linkedIssue.GetProperty("key").GetString().ShouldBe(key);
        linkedIssue.GetProperty("url").GetString().ShouldEndWith($"/browse/{key}");

        var fact = root.GetProperty("actual");
        fact.GetProperty("activeMinutes").GetInt32().ShouldBe(actual);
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
        item.GetProperty("actualActiveMinutes").GetInt32().ShouldBe(actual);
        item.GetProperty("withinRange").GetBoolean().ShouldBe(p15 <= actual && actual <= p85);
        item.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
    }

    [DockerFact]
    public async Task ASyncThatChangesNothing_LeavesTheFactAndItsTimestampAlone()
    {
        var w = await fixture.NewWorldAsync();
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
        var w = await fixture.NewWorldAsync();
        var truth = Truth.Eligible("DEMO").First(t => !t.Reopened && !t.UsesHistoricalStatus);
        var id = await w.CreateForecastIdAsync(w.Lead);
        var calls = fixture.Factory.Adapter.Calls;

        using var linked = await w.LinkOkAsync(w.Lead, id, truth.Key);

        fixture.Factory.Adapter.Calls.ShouldBe(calls, "the issue is in the history: the tracker need not be asked");
        var root = linked.RootElement;
        var issue = await w.IssueAsync(truth.Key);
        root.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        var actual = root.GetProperty("actual").GetProperty("activeMinutes").GetInt32();
        actual.ShouldBe(issue.ActiveMinutes!.Value);
        actual.ShouldBe(truth.ActiveMinutes, "the generator built the issue to have this active time");
        var p15 = root.GetProperty("p15Minutes").GetInt32();
        var p85 = root.GetProperty("p85Minutes").GetInt32();
        root.GetProperty("actual").GetProperty("withinRange").GetBoolean().ShouldBe(p15 <= actual && actual <= p85);
    }

    [DockerFact]
    public async Task IssueThatIsNotUsable_IsLinked_ButGivesNoFact()
    {
        var w = await fixture.NewWorldAsync();
        var excluded = Truth.Completed("DEMO").First(t => t.Category != Planner.Infrastructure.Trackers.Fake.Data.FakeIssueCategory.Eligible);
        var id = await w.CreateForecastIdAsync(w.Lead);

        using var linked = await w.LinkOkAsync(w.Lead, id, excluded.Key);

        var issue = await w.IssueAsync(excluded.Key);
        issue.IsEligible.ShouldBeFalse();
        linked.RootElement.GetProperty("linkedIssue").GetProperty("issueId").GetGuid().ShouldBe(issue.Id);
        linked.RootElement.IsNullOrMissing("actual").ShouldBeTrue();
    }

    // ---- d: an issue only the tracker knows ----------------------------------------------------------------------------

    [DockerFact]
    public async Task NewIssueOfTheTracker_IsLinkedByKey_AndFoundByTheNextImport()
    {
        var w = await fixture.NewWorldAsync();
        fixture.Factory.Source.Add("DEMO", MutableFakeDataSource.Completed("DEMO", 9001, FeedbackWorld.CompletedAt));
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
        stored.Actual.ShouldBe(issue.ActiveMinutes);
        using var read = await w.GetForecastAsync(w.Lead, id);
        read.RootElement.GetProperty("linkedIssue").GetProperty("key").GetString().ShouldBe("DEMO-9001");
        read.RootElement.GetProperty("actual").GetProperty("activeMinutes").GetInt32().ShouldBe(issue.ActiveMinutes!.Value);
    }

    // ---- e: the active time changes ------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ChangedCalendar_RecomputesTheIssue_AndTheFactFollows()
    {
        var w = await fixture.NewWorldAsync();
        var issue = (await w.EligibleIssuesAsync()).First(i => i.ActiveMinutes is >= 1500 and <= 3000);
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (var linked = await w.LinkOkAsync(w.Lead, id, issue.Key))
        {
            linked.RootElement.GetProperty("actual").GetProperty("activeMinutes").GetInt32().ShouldBe(issue.ActiveMinutes!.Value);
        }

        var filledBefore = (await w.StoredLinkAsync(id)).FilledAt!.Value;

        // Half a working day instead of a whole one: every issue has less active time. The recomputation runs by itself.
        var changed = await w.World.SendAsync(
            HttpMethod.Put,
            "/calendar",
            new
            {
                timeZone = "Europe/Kyiv",
                workDays = WorkingWeek,
                workHours = new[] { new { from = "09:00", to = "13:00" } },
                holidays = Array.Empty<string>(),
            });
        (await changed.ExpectAsync(HttpStatusCode.OK)).Dispose();

        var after = await w.IssueAsync(issue.Key);
        after.IsEligible.ShouldBeTrue("the scenario needs the issue to stay usable");
        after.ActiveMinutes.ShouldNotBe(issue.ActiveMinutes, "the shorter day must change the active time");

        using var read = await w.GetForecastAsync(w.Lead, id);
        read.RootElement.GetProperty("actual").GetProperty("activeMinutes").GetInt32().ShouldBe(after.ActiveMinutes!.Value);
        (await w.StoredLinkAsync(id)).FilledAt!.Value.ShouldBeGreaterThan(filledBefore);
    }

    // ---- f: reopened ---------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ReopenedIssue_TakesTheFactBack_ButTheLinkStays()
    {
        var w = await fixture.NewWorldAsync();
        var key = FeedbackWorld.PlainCompletedKeys()[1];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (var linked = await w.LinkOkAsync(w.Lead, id, key))
        {
            linked.RootElement.IsNullOrMissing("actual").ShouldBeFalse();
        }

        fixture.Factory.Source.Reopen("DEMO", key, FeedbackWorld.CompletedAt);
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
        var w = await fixture.NewWorldAsync();
        var key = FeedbackWorld.PlainCompletedKeys()[2];
        var id = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, id, key))
        {
        }

        fixture.Factory.Source.Remove("DEMO", key);
        await w.FullAsync();

        (await w.IssueAsync(key)).DeletedInTracker.ShouldBeTrue();
        (await w.StoredLinkAsync(id)).Actual.ShouldBeNull();
    }

    // ---- g: wrong keys -------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Link_KeyTheTrackerDoesNotKnow_IsRejected_AndNothingIsStored()
    {
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, "DEMO-99999999")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "not_found");

        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
    }

    [DockerFact]
    public async Task Link_KeyOfAnotherProject_IsWrongProject_AndTheTrackerIsNotAsked()
    {
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);
        var calls = fixture.Factory.Adapter.Calls;

        await (await w.LinkAsync(w.Lead, id, "SMALL-1")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "wrong_project");

        fixture.Factory.Adapter.Calls.ShouldBe(calls);
    }

    [DockerTheory]
    [InlineData("garbage")]
    [InlineData("DEMO-")]
    [InlineData("DEMO-1-2")]
    [InlineData("1DEMO-5")]
    public async Task Link_BadlyFormedKey_IsRejected(string key)
    {
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, key)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "invalid_format");
    }

    [DockerFact]
    public async Task Link_MissingKey_IsRequired()
    {
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        await (await w.LinkAsync(w.Lead, id, null)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "issueKey", "required");
    }

    // ---- who, and what is final -----------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Link_OfSomebodyElsesForecast_IsNotFound_ATeamLeadIncluded_AndAStrangerSeesNoProject()
    {
        var w = await fixture.NewWorldAsync();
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
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);

        var response = await w.LinkAsync(null, id, "DEMO-1");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task ForecastWithAFact_CannotBeLinkedAgainOrUnlinked()
    {
        var w = await fixture.NewWorldAsync();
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
        var w = await fixture.NewWorldAsync();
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
        var w = await fixture.NewWorldAsync();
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
        var w = await fixture.NewWorldAsync();
        var id = await w.CreateForecastIdAsync(w.Lead);
        fixture.Factory.Source.Add("DEMO", MutableFakeDataSource.Completed("DEMO", 9002, FeedbackWorld.CompletedAt));

        // The connection of the project now points at a host that is down.
        await fixture.Factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE planner.tracker_connection SET base_url = 'https://down.fake.local' WHERE id = {w.World.ConnectionId}", Ct);
            return 0;
        });

        var response = await w.LinkAsync(w.Lead, id, "DEMO-9002");

        await response.AssertProblemAsync(HttpStatusCode.BadGateway, "tracker.unavailable");
        (await w.StoredLinkAsync(id)).ShouldBe((null, null, null, null));
    }
}
