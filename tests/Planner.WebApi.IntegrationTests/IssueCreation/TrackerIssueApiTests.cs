using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Predictions;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.IssueCreation;

/// <summary>Plan 15 (UC-10) over HTTP and a real database: the setting of a connection and the creation of an issue from a forecast.</summary>
[Collection(IssueCreationTestGroup.Name)]
[Trait("UC", "UC-10")]
public class TrackerIssueApiTests
{
    private readonly IssueCreationFixture _fixture;

    public TrackerIssueApiTests(IssueCreationFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IssueCreationApiFactory Factory => _fixture.Factory;

    private SyncWorld Demo => _fixture.Demo;

    private Task<(string? Key, Guid? IssueId, LinkSource Source)> StoredAsync(Guid forecastId)
        => Factory.QueryAsync(async db =>
        {
            var row = await db.Predictions.AsNoTracking().SingleAsync(p => p.Id == forecastId, Ct);
            return (row.LinkedExternalKey, row.LinkedIssueId, row.LinkedSource);
        });

    private Task<List<(string Action, Guid? ProjectId, string? Details)>> AuditAsync(Guid targetId)
        => Factory.QueryAsync(async db => (await db.AuditLog.AsNoTracking().Where(entry => entry.TargetId == targetId.ToString()).OrderBy(entry => entry.Id).ToListAsync(Ct))
            .Select(entry => (entry.Action, entry.ProjectId, entry.Details is null ? null : JsonSerializer.Serialize(entry.Details)))
            .ToList());

    // ---- The setting of the connection ------------------------------------------------------------------------------------

    [Fact]
    public async Task Settings_OnlyTheOwnerChangesThem_TheyShowInTheConnectionAndTheProject_AndAreAudited()
    {
        await _fixture.AllowAsync(false);
        var auditBefore = (await AuditAsync(Demo.ConnectionId)).Count;

        await (await _fixture.SettingsAsync(_fixture.Developer.AccessToken, new { allowIssueCreation = true }))
            .AssertProblemAsync(HttpStatusCode.NotFound, "connection.not_found");
        (await _fixture.SettingsAsync(null, new { allowIssueCreation = true })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await (await _fixture.SettingsAsync(Demo.Token, new { }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "allowIssueCreation", "required");
        await ShowsAsync(false);

        using var changed = await (await _fixture.SettingsAsync(Demo.Token, new { allowIssueCreation = true })).ExpectAsync(HttpStatusCode.OK);
        changed.RootElement.GetProperty("allowIssueCreation").GetBoolean().ShouldBeTrue();
        changed.RootElement.GetProperty("canCreateIssues").GetBoolean().ShouldBeTrue();
        changed.RootElement.GetRawText().ShouldNotContain(IssueCreationFixture.TrackerToken);
        await ShowsAsync(true);
        (await _fixture.SettingsAsync(Demo.Token, new { allowIssueCreation = true })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var added = (await AuditAsync(Demo.ConnectionId)).Skip(auditBefore).ShouldHaveSingleItem("the same value again records nothing");
        added.Action.ShouldBe("connection.issue_creation_enabled");
        added.ProjectId.ShouldBeNull();
        using var journal = await Demo.GetJsonAsync("/audit?pageSize=100");
        journal.RootElement.GetRawText().ShouldNotContain("issue_creation");

        async Task ShowsAsync(bool allowed)
        {
            using var connections = await (await SyncWorld.SendAsync(Demo.Client, HttpMethod.Get, "/api/v1/connections", Demo.Token)).ExpectAsync(HttpStatusCode.OK);
            var connection = connections.RootElement.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == Demo.ConnectionId);
            connection.GetProperty("allowIssueCreation").GetBoolean().ShouldBe(allowed);
            connection.GetProperty("canCreateIssues").GetBoolean().ShouldBeTrue();

            // Every member sees whether the button makes sense, without seeing the connection.
            using var project = await Demo.GetJsonAsync(string.Empty, _fixture.Developer.AccessToken);
            project.RootElement.GetProperty("capabilities").GetProperty("supportsIssueCreation").GetBoolean().ShouldBe(allowed);
        }
    }

    // ---- Success ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WithTheOptionOn_MakesTheIssue_LinksTheForecast_AndRecordsIt()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync(_fixture.Developer.AccessToken);
        var mark = Factory.Logs.Mark();

        var response = await _fixture.CreateIssueAsync(forecastId, token: _fixture.Developer.AccessToken);

        using var json = await response.ExpectAsync(HttpStatusCode.Created);
        var key = json.RootElement.GetProperty("key").GetString()!;
        key.ShouldStartWith("DEMO-");
        int.Parse(key["DEMO-".Length..], System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBeGreaterThan(Truth.Project("DEMO").Issues.Count, "the number is above every key of the demo data");
        json.RootElement.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);
        json.RootElement.GetProperty("skippedComponents").EnumerateArray().Select(item => item.GetString()).ShouldBe(["nowhere"]);
        json.RootElement.GetProperty("sanitizedLabels").EnumerateArray().Select(item => item.GetString()).ShouldBe(["large_files"]);
        json.RootElement.GetProperty("estimateSkipped").GetBoolean().ShouldBeFalse();
        var forecast = json.RootElement.GetProperty("forecast");
        forecast.GetProperty("linkedExternalKey").GetString().ShouldBe(key);
        forecast.GetProperty("linkedSource").GetString().ShouldBe("created");
        forecast.GetProperty("actualStatus").GetString().ShouldBe("pending");
        forecast.GetProperty("linkedIssue").ValueKind.ShouldBe(JsonValueKind.Null);

        (await StoredAsync(forecastId)).ShouldBe((key, null, LinkSource.Created));
        Factory.Source.Projects.Single(project => project.Key == "DEMO").Issues.ShouldNotContain(issue => issue.Key == key);
        (await Factory.QueryAsync(db => db.Issues.AnyAsync(issue => issue.ExternalKey == key, Ct))).ShouldBeFalse();

        var audit = await AuditAsync(forecastId);
        var created = audit.Single(entry => entry.Action == "forecast.issue_created");
        created.ProjectId.ShouldBe(Demo.ProjectId);
        created.Details.ShouldBe($$"""{"issueKey":"{{key}}"}""");
        using var journal = await Demo.GetJsonAsync("/audit?pageSize=100");
        journal.RootElement.GetRawText().ShouldNotContain("forecast.issue_created");
        journal.RootElement.GetRawText().ShouldNotContain(key);

        Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("tracker token", IssueCreationFixture.TrackerToken),
            ("title", "Export download csv archive dump"),
            ("description", "times out"));

        using var read = await _fixture.GetForecastAsync(forecastId, _fixture.Developer.AccessToken);
        read.RootElement.GetProperty("linkedSource").GetString().ShouldBe("created");
    }

    [Fact]
    public async Task Create_WithoutTheFlags_NothingOfTheEstimateOrTheRangeReachesTheTracker()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();

        (await _fixture.CreateIssueAsync(forecastId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var request = Factory.Creator.Requests.ShouldHaveSingleItem();
        request.ProjectKey.ShouldBe("DEMO");
        request.Summary.ShouldBe("Export download csv archive dump");
        request.Description.ShouldBe("The export of a large report times out.");
        request.IssueTypeName.ShouldBe("story");
        request.Components.ShouldBe(["export", "nowhere"]);
        request.Labels.ShouldBe(["export", "large files"]);
        request.OriginalEstimateMinutes.ShouldBeNull();
    }

    [Fact]
    public async Task Create_WithTheFlags_SendsTheEstimateAndTheRange()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();

        (await _fixture.CreateIssueAsync(forecastId, new { includeEstimate = true, includeForecastRange = true, summary = "Export\nreports" }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);

        var request = Factory.Creator.Requests.ShouldHaveSingleItem();
        request.Summary.ShouldBe("Export reports");
        request.OriginalEstimateMinutes.ShouldBe(300);
        var lines = request.Description!.Split("\n\n");
        lines.Length.ShouldBe(2);
        lines[1].ShouldStartWith("Прогноз Planner: ");
        lines[1].ShouldContain("(P15–P85), медіана ");
    }

    // ---- Refusals ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WithTheOptionOff_IsForbidden_AndNothingHappens()
    {
        await _fixture.AllowAsync(false);
        var forecastId = await _fixture.ForecastAsync();

        await (await _fixture.CreateIssueAsync(forecastId)).AssertProblemAsync(HttpStatusCode.Forbidden, "tracker.issue_creation_disabled");

        Factory.Creator.Requests.ShouldBeEmpty();
        (await StoredAsync(forecastId)).ShouldBe((null, null, LinkSource.Manual));
        (await AuditAsync(forecastId)).ShouldNotContain(entry => entry.Action == "forecast.issue_created");
    }

    [Fact]
    public async Task Create_Twice_MakesOneIssue_TheSecondTimeIsAlreadyLinked()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        (await _fixture.CreateIssueAsync(forecastId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        await (await _fixture.CreateIssueAsync(forecastId)).AssertProblemAsync(HttpStatusCode.Conflict, "forecast.already_linked");

        Factory.Creator.Requests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_TwoRequestsAtTheSameTime_TheSecondIsTurnedAway_AndOneRequestReachesTheTracker(bool firstEndsUnavailable)
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Factory.Creator.Failure = firstEndsUnavailable ? TrackerErrors.Unavailable() : null;
        Factory.Creator.WhileCreating = async () =>
        {
            // Only the first call is held: a second one that got through must fail an assertion, not hang the test.
            if (Interlocked.Increment(ref calls) == 1)
            {
                inside.TrySetResult();
                await release.Task;
            }
        };

        var first = _fixture.CreateIssueAsync(forecastId);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Answered while the first request is still in the tracker.
        var second = await _fixture.CreateIssueAsync(forecastId).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await second.AssertProblemAsync(HttpStatusCode.Conflict, "forecast.creation_in_progress");
        release.SetResult();

        if (firstEndsUnavailable)
        {
            await (await first).AssertProblemAsync(HttpStatusCode.BadGateway, "tracker.unavailable");
            Factory.Creator.Requests.Count.ShouldBe(1);

            // A new request, made after the first has ended, is the user's own decision and goes to the tracker.
            Factory.Creator.Failure = null;
            (await _fixture.CreateIssueAsync(forecastId)).StatusCode.ShouldBe(HttpStatusCode.Created);
            Factory.Creator.Requests.Count.ShouldBe(2);
        }
        else
        {
            (await first).StatusCode.ShouldBe(HttpStatusCode.Created);
            Factory.Creator.Requests.Count.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Create_FromARefusal_IsRefused()
    {
        await _fixture.AllowAsync();
        using var forecast = await (await Demo.SendAsync(HttpMethod.Post, "/forecasts", IssueCreationFixture.ForecastRequest(type: "no such type")))
            .ExpectAsync(HttpStatusCode.Created);
        forecast.RootElement.GetProperty("status").GetString().ShouldBe("abstained");

        await (await _fixture.CreateIssueAsync(forecast.RootElement.GetProperty("id").GetGuid()))
            .AssertProblemAsync(HttpStatusCode.Conflict, "forecast.refused");

        Factory.Creator.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_FromSomebodyElsesForecast_IsNotFound_AndAStrangerSeesNoProject()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync(_fixture.Developer.AccessToken);

        await (await _fixture.CreateIssueAsync(forecastId)).AssertProblemAsync(HttpStatusCode.NotFound, "forecast.not_found");
        await (await _fixture.CreateIssueAsync(forecastId, token: _fixture.Stranger.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await SyncWorld.SendAsync(Demo.Client, HttpMethod.Post, $"/api/v1/projects/{Demo.ProjectId}/forecasts/{forecastId}/tracker-issue", null, new { }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        Factory.Creator.Requests.ShouldBeEmpty();
        (await StoredAsync(forecastId)).Key.ShouldBeNull();
    }

    [Fact]
    public async Task Create_AnUnknownIssueType_ListsTheTypesOfTheProject()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();

        var response = await _fixture.CreateIssueAsync(forecastId, new { issueTypeName = "Initiative" });

        using var problem = await response.ExpectAsync(HttpStatusCode.BadRequest);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("tracker.issue_type_not_found");
        var available = problem.RootElement.GetProperty("availableIssueTypes").EnumerateArray().Select(item => item.GetString()).ToList();
        // Every issue of the project, the ones of the backlog included (plan 17 added the type Spike there).
        available.ShouldBe(
            Truth.Project("DEMO").AllIssues.Select(issue => issue.IssueType).Distinct().Order(StringComparer.Ordinal).Select(type => (string?)type));
        (await StoredAsync(forecastId)).Key.ShouldBeNull();
    }

    [Fact]
    public async Task Create_WhatTheTrackerRefuses_IsToldInTrackerMessages_AndNeverLogged()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        Factory.Creator.Failure = TrackerErrors.ValidationFailed(["customfield_1: Team Quokka is required."]);
        var mark = Factory.Logs.Mark();

        var response = await _fixture.CreateIssueAsync(forecastId);

        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = await response.ExpectAsync(HttpStatusCode.BadRequest);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("tracker.validation_failed");
        problem.RootElement.GetProperty("trackerMessages").EnumerateArray().Select(item => item.GetString())
            .ShouldBe(["customfield_1: Team Quokka is required."]);
        (await StoredAsync(forecastId)).Key.ShouldBeNull();
        Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(("tracker message", "Quokka"), ("tracker token", IssueCreationFixture.TrackerToken));
    }

    [Fact]
    public async Task Create_ATitleLongerThanASummary_AsksForASummary()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync(request: IssueCreationFixture.ForecastRequest("Export download csv archive dump " + new string('x', 240)));

        await (await _fixture.CreateIssueAsync(forecastId)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "summary", "too_long");
        await (await _fixture.CreateIssueAsync(forecastId, new { summary = new string('x', 256) }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "summary", "too_long");
        await (await _fixture.CreateIssueAsync(forecastId, new { description = new string('x', 32_001), summary = "ok" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "description", "too_long");
        Factory.Creator.Requests.ShouldBeEmpty();

        (await _fixture.CreateIssueAsync(forecastId, new { summary = new string('x', 255), description = new string('ї', 32_000) }))
            .StatusCode.ShouldBe(HttpStatusCode.Created, "a description at the limit fits in the body of the request");
    }

    // ---- Created, but not saved; and what comes after ----------------------------------------------------------------------

    [Fact]
    public async Task Create_LinkedByHandMeanwhile_AnswersWithTheKeyOfTheNewIssue_AndKeepsTheLink()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        var existing = Truth.Project("DEMO").Issues.First(issue => issue.IsDone).Key;
        Factory.Creator.WhileCreating = async () =>
            (await Demo.SendAsync(HttpMethod.Put, $"/forecasts/{forecastId}/link", new { issueKey = existing })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var mark = Factory.Logs.Mark();

        var response = await _fixture.CreateIssueAsync(forecastId);

        using var problem = await response.ExpectAsync(HttpStatusCode.Conflict);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("forecast.issue_created_not_linked");
        var key = problem.RootElement.GetProperty("issueKey").GetString().ShouldNotBeNull();
        key.ShouldNotBe(existing);
        var stored = await StoredAsync(forecastId);
        stored.Key.ShouldBe(existing);
        stored.Source.ShouldBe(LinkSource.Manual);
        Factory.Logs.EventsSince(mark).ShouldContain(logged => logged.Rendered.Contains(key, StringComparison.Ordinal), "the key is logged so that the link can be made by hand");
    }

    [Fact]
    public async Task Create_ThenTheImportBringsTheCompletedIssue_TheForecastGetsItsActualTime()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        using var created = await (await _fixture.CreateIssueAsync(forecastId)).ExpectAsync(HttpStatusCode.Created);
        var key = created.RootElement.GetProperty("key").GetString()!;

        // The issue as the tracker would show it once the team has done the work.
        var number = int.Parse(key["DEMO-".Length..], System.Globalization.CultureInfo.InvariantCulture);
        Factory.Source.Add("DEMO", MutableFakeDataSource.Completed("DEMO", number, DateTimeOffset.UtcNow, timeSpentMinutes: 275));
        try
        {
            await Demo.StartSyncAcceptedAsync("incremental");

            using var read = await _fixture.GetForecastAsync(forecastId);
            read.RootElement.GetProperty("actualStatus").GetString().ShouldBe("available");
            read.RootElement.GetProperty("actual").GetProperty("effortMinutes").GetInt32().ShouldBe(275);
            read.RootElement.GetProperty("linkedSource").GetString().ShouldBe("created");
            read.RootElement.GetProperty("linkedIssue").GetProperty("key").GetString().ShouldBe(key);
        }
        finally
        {
            Factory.Source.Reset();
        }
    }

    [Fact]
    public async Task AfterCreation_Unlinking_GivesAManualForecastAgain()
    {
        await _fixture.AllowAsync();
        var forecastId = await _fixture.ForecastAsync();
        (await _fixture.CreateIssueAsync(forecastId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var unlinked = await (await Demo.SendAsync(HttpMethod.Delete, $"/forecasts/{forecastId}/link")).ExpectAsync(HttpStatusCode.OK);

        unlinked.RootElement.GetProperty("linkedSource").GetString().ShouldBe("manual");
        unlinked.RootElement.GetProperty("linkedExternalKey").ValueKind.ShouldBe(JsonValueKind.Null);
        (await StoredAsync(forecastId)).ShouldBe((null, null, LinkSource.Manual));
    }
}
