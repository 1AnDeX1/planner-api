using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Queries;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>The read side of the issues for forecasts: display, search of "add an analog", details.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class IssueQueriesTests(PostgresFixture postgres) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static async Task<IssueWorld> WorldWithAsync(PostgresFixture postgres, params (string Key, string Summary)[] issues)
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var number = 1;
        foreach (var (key, summary) in issues)
        {
            await world.SaveNewIssueAsync((10000 + number++).ToString(System.Globalization.CultureInfo.InvariantCulture), key, summary);
        }

        return world;
    }

    private static async Task<IReadOnlyList<string>> SearchAsync(IssueWorld world, string q, int limit = 10)
    {
        await using var db = world.OpenContext();
        var found = await new IssueQueries(db).SearchEligibleAsync(world.ProjectId, q, limit, Ct);
        return [.. found.Select(item => item.Key)];
    }

    [DockerFact]
    public async Task Search_FindsOnlyUsableIssues()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"), ("SCRUM-2", "Export of invoices"), ("SCRUM-3", "Export of orders"), ("SCRUM-4", "Export of users"));
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.issue SET is_eligible = false, ineligible_reason = 'below_min_threshold' WHERE external_key = 'SCRUM-2'");
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.issue SET deleted_in_tracker = true WHERE external_key = 'SCRUM-3'");

        var found = await SearchAsync(world, "export");

        found.Order().ShouldBe(["SCRUM-1", "SCRUM-4"]);
    }

    [DockerFact]
    public async Task Search_PutsTheExactKeyFirst_ThenKeyPrefixes_ThenNames()
    {
        var world = await WorldWithAsync(
            postgres,
            ("SCRUM-100", "Something else entirely"),
            ("SCRUM-10", "About scrum-1 in the name"),
            ("SCRUM-1", "The first"),
            ("SCRUM-11", "Another"));

        var found = await SearchAsync(world, "scrum-1");

        found[0].ShouldBe("SCRUM-1");
        found.Skip(1).Take(3).Order().ShouldBe(["SCRUM-10", "SCRUM-100", "SCRUM-11"]);
        found.Count.ShouldBe(4);
    }

    [DockerFact]
    public async Task Search_ByName_OrdersBySimilarity()
    {
        var world = await WorldWithAsync(
            postgres,
            ("SCRUM-1", "Export of the monthly sales report to Excel with charts"),
            ("SCRUM-2", "Export report"),
            ("SCRUM-3", "Report export tweaks and many other things in this long title"));

        var found = await SearchAsync(world, "export report");

        found[0].ShouldBe("SCRUM-2");
    }

    [DockerFact]
    public async Task Search_PercentAndUnderscore_AreNotPatterns()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Raise the limit to 50% of users"), ("SCRUM-2", "Raise the limit to 500 users"), ("SCRUM-3", "snake_case names"), ("SCRUM-4", "snakeXcase names"));

        (await SearchAsync(world, "0%")).ShouldBe(["SCRUM-1"]);
        (await SearchAsync(world, "%%")).ShouldBeEmpty();
        (await SearchAsync(world, "ke_c")).ShouldBe(["SCRUM-3"]);
        (await SearchAsync(world, "__")).ShouldBeEmpty();
    }

    [DockerFact]
    public async Task Search_Backslash_IsAnOrdinaryCharacter()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", @"Path C:\temp is wrong"), ("SCRUM-2", "Path Ctemp is wrong"));

        (await SearchAsync(world, @"C:\te")).ShouldBe(["SCRUM-1"]);
        (await SearchAsync(world, @"\")).ShouldBe(["SCRUM-1"]);
    }

    [DockerFact]
    public async Task Search_RespectsTheLimit()
    {
        var world = await WorldWithAsync(postgres, [.. Enumerable.Range(1, 8).Select(i => ($"SCRUM-{i}", $"Report number {i}"))]);

        (await SearchAsync(world, "report", limit: 3)).Count.ShouldBe(3);
        (await SearchAsync(world, "report", limit: 20)).Count.ShouldBe(8);
    }

    [DockerFact]
    public async Task Search_NeverLooksIntoAnotherProject()
    {
        var mine = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"));
        await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"));

        (await SearchAsync(mine, "export")).Count.ShouldBe(1);
        await using var db = mine.OpenContext();
        (await new IssueQueries(db).SearchEligibleAsync(Guid.NewGuid(), "export", 10, Ct)).ShouldBeEmpty();
    }

    [DockerFact]
    public async Task Search_ReturnsWhatTheListNeeds()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-7", "Export of reports"));

        await using var db = world.OpenContext();
        var item = (await new IssueQueries(db).SearchEligibleAsync(world.ProjectId, "export", 10, Ct)).Single();

        item.Key.ShouldBe("SCRUM-7");
        item.Title.ShouldBe("Export of reports");
        item.IssueType.ShouldBe("Bug");
        item.ActiveMinutes.ShouldBeGreaterThan(0);
        item.Url.ShouldBe("https://tracker.example/browse/SCRUM-7");
        item.CompletedAt.ShouldBe(IssueWorld.At(3, 15));
    }

    [DockerFact]
    public async Task Details_HaveTheTimelineInOrder_AndNoPerson()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"));
        await using var db = world.OpenContext();
        var queries = new IssueQueries(db);
        var id = (await queries.SearchEligibleAsync(world.ProjectId, "SCRUM-1", 1, Ct)).Single().IssueId;

        var details = await queries.GetDetailsAsync(world.ProjectId, id, Ct);

        details.ShouldNotBeNull();
        details.Key.ShouldBe("SCRUM-1");
        details.Description.ShouldBe("Large files only");
        details.DescriptionTruncated.ShouldBeFalse();
        details.Complexity.ShouldBe(6);
        details.StoryPoints.ShouldBe(3.5m);
        details.Timeline.Select(t => t.StatusName).ShouldBe(["To Do", "In Progress", "Blocked", "In Progress", "Done"]);
        details.Timeline.Select(t => t.Role).ShouldBe([StatusRole.NotCounted, StatusRole.InWork, StatusRole.Waiting, StatusRole.InWork, StatusRole.NotCounted]);
        details.Timeline.Select(t => t.StartAt).ShouldBe(details.Timeline.Select(t => t.StartAt).Order());
        details.Timeline[^1].EndAt.ShouldBeNull();
        details.Episodes.ShouldBe(2);

        // The shape of the answer has no member for a person at all.
        typeof(Planner.Application.Features.Issues.IssueDetailsDto).GetProperties()
            .Select(p => p.Name)
            .ShouldNotContain(name => name.Contains("Assignee", StringComparison.OrdinalIgnoreCase) || name.Contains("Person", StringComparison.OrdinalIgnoreCase) || name.Contains("Account", StringComparison.OrdinalIgnoreCase));
        typeof(Planner.Application.Features.Issues.IssueTimelineItemDto).GetProperties()
            .Select(p => p.Name)
            .ShouldNotContain(name => name.Contains("Person", StringComparison.OrdinalIgnoreCase));
    }

    [DockerFact]
    public async Task Details_OfAnUnusableOrForeignIssue_AreNull()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"), ("SCRUM-2", "Export of invoices"));
        await using var db = world.OpenContext();
        var queries = new IssueQueries(db);
        var ids = await db.Issues.Select(i => new { i.Id, i.ExternalKey }).ToListAsync(Ct);
        var usable = ids.Single(i => i.ExternalKey == "SCRUM-1").Id;
        var other = ids.Single(i => i.ExternalKey == "SCRUM-2").Id;
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.issue SET deleted_in_tracker = true WHERE external_key = 'SCRUM-2'");

        (await queries.GetDetailsAsync(world.ProjectId, usable, Ct)).ShouldNotBeNull();
        (await queries.GetDetailsAsync(world.ProjectId, other, Ct)).ShouldBeNull("deleted in the tracker");
        (await queries.GetDetailsAsync(Guid.NewGuid(), usable, Ct)).ShouldBeNull("another project");
        (await queries.GetDetailsAsync(world.ProjectId, Guid.NewGuid(), Ct)).ShouldBeNull("no such issue");
    }

    [DockerFact]
    public async Task Details_CutALongDescription()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"));
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.issue SET description_plain = repeat('x', 5000)");
        await using var db = world.OpenContext();
        var queries = new IssueQueries(db);
        var id = (await queries.SearchEligibleAsync(world.ProjectId, "SCRUM-1", 1, Ct)).Single().IssueId;

        var details = await queries.GetDetailsAsync(world.ProjectId, id, Ct);

        details!.Description.Length.ShouldBe(IssueQueries.MaxDescriptionLength);
        details.DescriptionTruncated.ShouldBeTrue();
    }

    [DockerFact]
    public async Task Display_AnswersForTheProjectOnly()
    {
        var world = await WorldWithAsync(postgres, ("SCRUM-1", "Export of reports"));
        await using var db = world.OpenContext();
        var queries = new IssueQueries(db);
        var id = (await queries.SearchEligibleAsync(world.ProjectId, "SCRUM-1", 1, Ct)).Single().IssueId;

        var mine = await queries.GetDisplayAsync(world.ProjectId, [id], Ct);
        var foreign = await queries.GetDisplayAsync(Guid.NewGuid(), [id], Ct);

        mine[id].ShouldBe(new Planner.Application.Abstractions.Persistence.IssueDisplay("SCRUM-1", "Export of reports", "https://tracker.example/browse/SCRUM-1", "Bug"));
        foreign.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(@"50%", @"50\%")]
    [InlineData("a_b", @"a\_b")]
    [InlineData(@"c:\x", @"c:\\x")]
    [InlineData(@"%_\", @"\%\_\\")]
    public void EscapeLikePattern_EscapesTheThreeSpecialCharacters(string text, string expected)
        => IssueQueries.EscapeLikePattern(text).ShouldBe(expected);
}
