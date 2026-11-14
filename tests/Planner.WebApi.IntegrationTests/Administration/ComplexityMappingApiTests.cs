using System.Net;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>Plan 09, test 9: the story points → complexity mapping of a project that has a real imported history.</summary>
[Collection(AdminTestGroup.Name)]
public class ComplexityMappingApiTests(AdminFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Rule(decimal From, decimal To, int Level);

    // 5 story points are in a gap: they must end up without a complexity.
    private static readonly Rule[] Rules = [new(0, 1, 2), new(2, 3, 4), new(8, 13, 9)];

    private static int? Expected(decimal? storyPoints)
        => storyPoints is { } points ? Rules.Where(rule => points >= rule.From && points <= rule.To).Select(rule => (int?)rule.Level).FirstOrDefault() : null;

    private static object Body(IEnumerable<Rule> rules) => new { rules = rules.Select(rule => new { from = rule.From, to = rule.To, level = rule.Level }).ToArray() };

    private async Task<List<(Guid Id, int? ActiveMinutes)>> ActiveMinutesAsync(Guid projectId)
        => await fixture.Factory.QueryAsync(async db => (await db.Issues.AsNoTracking()
                .Where(issue => issue.ProjectId == projectId)
                .OrderBy(issue => issue.Id)
                .Select(issue => new { issue.Id, issue.ActiveMinutes })
                .ToListAsync(Ct))
            .Select(row => (row.Id, row.ActiveMinutes))
            .ToList());

    private static async Task<(int Total, int Recomputes, string? NewestRecomputeStatus)> RunsAsync(SyncWorld world)
    {
        using var json = await world.GetJsonAsync("/sync-runs?pageSize=100");
        var runs = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var recomputes = runs.Where(run => run.GetProperty("kind").GetString() == "recompute").ToArray();
        return (json.RootElement.GetProperty("totalCount").GetInt32(), recomputes.Length, recomputes.FirstOrDefault().ValueKind == System.Text.Json.JsonValueKind.Undefined ? null : recomputes[0].GetProperty("status").GetString());
    }

    [DockerFact]
    public async Task UpdateComplexityMapping_RecomputesComplexityOfEveryIssue_WithoutTouchingActiveTimeOrTheTracker()
    {
        var factory = fixture.Factory;
        var world = fixture.Complexity;
        var before = await AdminSupport.VersionsAsync(factory, world.ProjectId);
        var minutesBefore = await ActiveMinutesAsync(world.ProjectId);
        var runsBefore = await RunsAsync(world);
        minutesBefore.Count.ShouldBeGreaterThan(600);
        factory.Adapter.ResetCounts();

        using (var updated = await (await world.SendAsync(HttpMethod.Put, "/complexity-mapping", Body(Rules))).ExpectAsync(HttpStatusCode.OK))
        {
            updated.RootElement.GetProperty("source").GetString().ShouldBe("manual");
            updated.RootElement.GetProperty("version").GetInt32().ShouldBe(before.Complexity + 1);
            updated.RootElement.GetProperty("builtAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
            updated.RootElement.GetProperty("rules").EnumerateArray()
                .Select(rule => (rule.GetProperty("from").GetDecimal(), rule.GetProperty("to").GetDecimal(), rule.GetProperty("level").GetInt32()))
                .ShouldBe(Rules.Select(rule => (rule.From, rule.To, rule.Level)));
            AdminSupport.ShouldNotExposePeople(updated);
        }

        // Versions: complexity and index go up, the mapping of statuses does not (active time does not depend on complexity).
        var after = await AdminSupport.VersionsAsync(factory, world.ProjectId);
        after.Complexity.ShouldBe(before.Complexity + 1);
        after.Index.ShouldBeGreaterThan(before.Index);
        after.Mapping.ShouldBe(before.Mapping);

        // A recompute run is queued after the commit and, with the inline jobs of the tests, has finished.
        var runsAfter = await RunsAsync(world);
        runsAfter.Recomputes.ShouldBe(runsBefore.Recomputes + 1);
        runsAfter.NewestRecomputeStatus.ShouldBe("succeeded");

        // Every issue now has the complexity the rules give to its story points, computed here independently of the application.
        var features = await factory.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == world.ProjectId && issue.Features != null)
            .Select(issue => new { issue.IsEligible, StoryPoints = issue.Features!.StoryPoints, Complexity = issue.Features.Complexity, issue.Features.ComplexityMappingVersion })
            .ToListAsync(Ct));
        features.Count(row => row.IsEligible).ShouldBeGreaterThan(100);
        features.ShouldAllBe(row => row.ComplexityMappingVersion == after.Complexity);
        features.Where(row => row.IsEligible).ShouldAllBe(row => row.Complexity == Expected(row.StoryPoints));
        features.ShouldAllBe(row => row.Complexity == Expected(row.StoryPoints));
        features.Any(row => row.Complexity == null).ShouldBeTrue("some issues have no story points or fall in the gap");
        features.Any(row => row.Complexity != null).ShouldBeTrue();

        // Active time is exactly what it was, and the tracker was not called.
        (await ActiveMinutesAsync(world.ProjectId)).ShouldBe(minutesBefore);
        factory.Adapter.Calls.ShouldBe(0);

        // The same rules again (even in another order) change nothing: no version, no run.
        using (var again = await (await world.SendAsync(HttpMethod.Put, "/complexity-mapping", Body(Enumerable.Reverse(Rules)))).ExpectAsync(HttpStatusCode.OK))
        {
            again.RootElement.GetProperty("version").GetInt32().ShouldBe(after.Complexity);
        }

        (await AdminSupport.VersionsAsync(factory, world.ProjectId)).ShouldBe(after);
        (await RunsAsync(world)).Total.ShouldBe(runsAfter.Total);
        factory.Adapter.Calls.ShouldBe(0);
    }

    [DockerFact]
    public async Task UpdateComplexityMapping_InvalidBodies_AreRefusedWithCodesOnRules_AndChangeNothing()
    {
        var world = fixture.Complexity;
        var before = await AdminSupport.VersionsAsync(fixture.Factory, world.ProjectId);
        var rules51 = Enumerable.Range(0, 51).Select(i => new Rule(i * 2, i * 2 + 1, 1 + i % 10)).ToArray();

        (object Body, string Code, string Description)[] cases =
        [
            (Body([new Rule(0, 2, 1), new Rule(2, 3, 2)]), "overlap", "ranges that share a value"),
            (Body([new Rule(0, 5, 1), new Rule(2, 3, 2)]), "overlap", "one range inside another"),
            (Body([new Rule(0, 1, 11)]), "out_of_range", "level 11"),
            (Body([new Rule(0, 1, 0)]), "out_of_range", "level 0"),
            (Body([new Rule(3, 2, 1)]), "invalid", "from above to"),
            (Body(rules51), "too_many", "51 rules"),
            (Body([]), "required", "an empty list"),
            (new { }, "required", "no list at all"),
            (new { rules = new object?[] { null } }, "invalid", "a null rule"),
            (new { rules = new[] { new { from = 0, to = 1 } } }, "invalid", "a rule without a level"),
        ];

        foreach (var (body, code, description) in cases)
        {
            var response = await world.SendAsync(HttpMethod.Put, "/complexity-mapping", body);
            await response.AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "rules", code);
            (await AdminSupport.VersionsAsync(fixture.Factory, world.ProjectId)).ShouldBe(before, description);
        }
    }

    [DockerFact]
    public async Task UpdateComplexityMapping_AValueAtEveryBoundOfTheRange_IsInclusive()
    {
        // Another set than the first test's, so that the two do not depend on the order they run in.
        var world = fixture.Complexity;
        var response = await world.SendAsync(HttpMethod.Put, "/complexity-mapping", Body([new Rule(0, 3, 1), new Rule(5, 13, 10)]));

        using var json = await response.ExpectAsync(HttpStatusCode.OK);
        json.RootElement.GetProperty("rules").GetArrayLength().ShouldBe(2);
        var rows = await fixture.Factory.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == world.ProjectId && issue.Features != null && (issue.Features.StoryPoints == 3m || issue.Features.StoryPoints == 5m || issue.Features.StoryPoints == 13m))
            .Select(issue => new { StoryPoints = issue.Features!.StoryPoints, Complexity = issue.Features.Complexity })
            .ToListAsync(Ct));
        rows.Count.ShouldBeGreaterThan(0);
        rows.ShouldAllBe(row => row.Complexity == (row.StoryPoints == 3m ? 1 : 10), "3 is the last story point of the first range, 5 the first of the second, 13 the last of the second");
    }
}
