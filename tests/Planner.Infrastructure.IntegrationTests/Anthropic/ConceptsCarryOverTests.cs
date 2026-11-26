using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests.Anthropic;

/// <summary>
/// The concepts belong to the text of an issue. When the import rebuilds the snapshot of an issue whose text did not change they must stay (otherwise every import
/// would ask the service again for the whole overlap window); when the text changed they must go.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ConceptsCarryOverTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public ConceptsCarryOverTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IssueFeatures Rebuilt(string summary, string description)
        => IssueFeaturesBuilder.Build(
            new CreationSnapshot("Bug", ["Backend"], ["csv"], summary, description),
            new StoryPointsAtCreation(3.5m, StoryPointsOrigin.Creation),
            ComplexityMapping.Create(ComplexitySource.Manual, TestData.Now, [new ComplexityRule(0, 99999.99m, 6)]),
            1,
            TestData.Now.AddDays(1));

    private async Task<(IssueWorld World, Guid IssueId)> WorldWithConceptsAsync()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await using (var db = world.OpenContext())
        {
            db.Issues.Add(world.NewIssue("10001", "SCRUM-1", "Export report"));
            await db.SaveChangesAsync(Ct);
        }

        var id = await Sql.ScalarAsync<Guid>(world.ConnectionString, "SELECT id FROM planner.issue");
        await Sql.ExecuteAsync(
            world.ConnectionString,
            "UPDATE planner.issue_features SET concepts = ARRAY['export', 'report'], concepts_version = 'concepts-1', concepts_built_at = now()");
        return (world, id);
    }

    private static async Task ReplaceFeaturesAsync(IssueWorld world, string summary, string description)
    {
        await using var db = world.OpenContext();
        var issue = await db.Issues.SingleAsync(Ct);
        issue.ReplaceFeatures(Rebuilt(summary, description));
        await db.SaveChangesAsync(Ct);
    }

    [DockerFact]
    public async Task TheConcepts_AreReadWithTheSnapshot()
    {
        var (world, _) = await WorldWithConceptsAsync();

        await using var db = world.OpenContext();
        var features = (await db.Issues.AsNoTracking().SingleAsync(Ct)).Features!;

        features.Concepts.ShouldBe(["export", "report"]);
        features.ConceptsVersion.ShouldBe("concepts-1");
        features.ConceptsBuiltAt.ShouldNotBeNull();
    }

    [DockerFact]
    public async Task ASnapshotRebuiltForTheSameText_KeepsTheConcepts()
    {
        var (world, _) = await WorldWithConceptsAsync();

        await ReplaceFeaturesAsync(world, "Export report", "Large files only");

        await using var db = world.OpenContext();
        var features = (await db.Issues.AsNoTracking().SingleAsync(Ct)).Features!;
        features.Concepts.ShouldBe(["export", "report"]);
        features.ConceptsVersion.ShouldBe("concepts-1");
        features.BuiltAt.ShouldBe(TestData.Now.AddDays(1), "the snapshot itself is the new one");
    }

    [DockerFact]
    public async Task ASnapshotRebuiltForAnotherText_DropsTheConcepts()
    {
        var (world, _) = await WorldWithConceptsAsync();

        await ReplaceFeaturesAsync(world, "Export report", "A different description now");

        await using var db = world.OpenContext();
        var features = (await db.Issues.AsNoTracking().SingleAsync(Ct)).Features!;
        features.Concepts.ShouldBeNull();
        features.ConceptsVersion.ShouldBeNull();
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features WHERE concepts IS NOT NULL")).ShouldBe(0L);
    }

    [DockerFact]
    public async Task ANewIssue_HasNoConcepts_AndNullIsNotAnEmptyList()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await using (var db = world.OpenContext())
        {
            db.Issues.Add(world.NewIssue("10001", "SCRUM-1", "Export report"));
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features WHERE concepts IS NULL AND concepts_version IS NULL")).ShouldBe(1L);
    }
}
