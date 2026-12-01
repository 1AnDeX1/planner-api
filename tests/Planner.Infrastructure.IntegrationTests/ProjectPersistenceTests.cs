using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class ProjectPersistenceTests
{
    private static readonly DateTimeOffset Built = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _postgres;

    public ProjectPersistenceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static ComplexityMapping CustomMapping() => ComplexityMapping.Create(
        ComplexitySource.Auto,
        Built,
        [new ComplexityRule(0, 1, 2), new ComplexityRule(2, 2, 4), new ComplexityRule(3, 5, 6)]);

    private async Task<(string ConnectionString, Guid ProjectId)> SaveCustomProjectAsync()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        project.ChangeComplexityMapping(CustomMapping(), TestData.Now);
        project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 12, AlphaText = 0.5, AlphaLabels = 0.3, TextMode = TextMode.Claude, Seed = -7 }, TestData.Now);
        project.SetTrackerSettings(new Dictionary<string, string> { ["sprintFieldId"] = "customfield_10020" });
        await db.SaveChangesAsync();
        return (connectionString, project.Id);
    }

    [DockerFact]
    public async Task ValueObjects_RoundTripThroughTheDatabase()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        await using var db = PostgresFixture.CreateContext(connectionString);
        var loaded = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);

        loaded.ShouldNotBeNull();
        loaded.WorkDayMinutes.ShouldBe(480);
        loaded.ComplexityMapping.ShouldBe(CustomMapping());
        loaded.ForecastParameters.NCl.ShouldBe(12);
        loaded.ForecastParameters.AlphaText.ShouldBe(0.5);
        loaded.ForecastParameters.TextMode.ShouldBe(TextMode.Claude);
        loaded.ForecastParameters.Seed.ShouldBe(-7);
        loaded.ForecastParameters.Hash().ShouldNotBe(ForecastParameters.Default.Hash());
        loaded.EligibilitySettings.ShouldBe(EligibilitySettings.Default);
        loaded.TrackerSettings["sprintFieldId"].ShouldBe("customfield_10020");
        // The complexity mapping and the parameters each bumped the index version once on top of its initial 1.
        (loaded.ComplexityMappingVersion, loaded.IndexVersion).ShouldBe((1, 3));
    }

    [DockerFact]
    public async Task ComplexityMapping_IsStoredInTheDocumentedShape()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT complexity_mapping::text FROM planner.project WHERE id = @id", ("id", projectId));

        JsonAssert.Equivalent(
            """{ "source": "auto", "builtAt": "2026-10-16T09:00:00Z", "rules": [ { "from": 0, "to": 1, "level": 2 }, { "from": 2, "to": 2, "level": 4 }, { "from": 3, "to": 5, "level": 6 } ] }""",
            json!);
    }

    [DockerFact]
    public async Task EligibilitySettings_AreStoredInTheDocumentedShape()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT eligibility_settings::text FROM planner.project WHERE id = @id", ("id", projectId));

        JsonAssert.Equivalent(
            """{ "minTargetMinutes": 10, "excludedResolutions": ["Won't Fix","Duplicate","Cannot Reproduce","Won't Do"] }""",
            json!);
    }

    [DockerFact]
    public async Task ForecastParameters_AreStoredWithEveryDocumentedKey()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT forecast_parameters::text FROM planner.project WHERE id = @id", ("id", project.Id));

        // docs/DATABASE.md, 4.3.1
        JsonAssert.Equivalent(
            """
            { "alphaText": 0.6, "alphaLabels": 0.2, "alphaArea": 0.2, "nMin": 5, "sMin": 0.2, "wMax": 10, "epsBorder": 0.05, "nCl": 10, "analogsShown": 10,
              "riskMediumFrom": 0.3, "riskHighFrom": 0.6, "trustHighN": 15, "trustHighRatio": 3, "trustMediumN": 8, "trustMediumRatio": 5,
              "textMode": "words", "seed": 42, "kMinGroup": 5 }
            """,
            json!);
    }

    [DockerFact]
    public async Task ForecastParameters_OfAnEarlierEngine_AreReadWithTheNewKeysFilledFromTheDefaults()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        // What a project (or a forecast saved before plan 14) holds: the keys of the earlier engine, none of the new ones except the threshold of privacy.
        await Sql.ExecuteAsync(
            connectionString,
            "UPDATE planner.project SET forecast_parameters = '{\"tauDays\": 365, \"k\": 10, \"omega\": {\"type\": 1}, \"nMin\": 20, \"kMinGroup\": 4}'::jsonb WHERE id = @id",
            ("id", projectId));

        await using var db = PostgresFixture.CreateContext(connectionString);
        var loaded = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);

        loaded!.ForecastParameters.ShouldBe(ForecastParameters.Default with { NMin = 20, KMinGroup = 4 });
    }

    [DockerFact]
    public async Task TrackerSettings_DefaultToAnEmptyObject()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT tracker_settings::text FROM planner.project WHERE id = @id", ("id", project.Id));

        JsonAssert.Equivalent("{}", json!);
    }

    [DockerFact]
    public async Task ChangingAValueObject_IsDetectedAndPersisted()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid projectId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            projectId = (await TestData.AddProjectAsync(db)).Project.Id;
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);
            project!.ChangeComplexityMapping(CustomMapping(), TestData.Now.AddHours(1)).ShouldBeTrue();
            project.SetTrackerSettings(new Dictionary<string, string> { ["a"] = "b" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);
            project!.ComplexityMapping.Rules.Count.ShouldBe(3);
            project.TrackerSettings["a"].ShouldBe("b");
            project.ComplexityMappingVersion.ShouldBe(1);
            project.UpdatedAt.ShouldBe(TestData.Now.AddHours(1));
        }
    }

    [DockerFact]
    public async Task NotChangingAValueObject_IssuesNoUpdate()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        await using var second = PostgresFixture.CreateContext(connectionString);
        var loaded = await new ProjectRepository(second).GetAsync(project.Id, TestContext.Current.CancellationToken);

        loaded!.ChangeComplexityMapping(ComplexityMapping.Empty, TestData.Now).ShouldBeFalse();

        second.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task Repository_LoadsMembers_AndPersistsChildChanges()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid projectId;
        Guid developerId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var (userId, _, project) = await TestData.AddProjectAsync(db);
            projectId = project.Id;
            developerId = await TestData.AddUserAsync(db);
            project.AddMember(developerId, ProjectRole.Developer, userId, TestData.Now);
            await db.SaveChangesAsync();
        }

        // A tracked aggregate gains and changes children in one go: new rows must be inserted, existing ones updated.
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = (await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken))!;
            project.Members.Count.ShouldBe(2);

            project.ChangeMemberRole(developerId, ProjectRole.TeamLead);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = (await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken))!;
            project.Members.Single(m => m.UserId == developerId).Role.ShouldBe(ProjectRole.TeamLead);
        }
    }

    [DockerFact]
    public async Task Repository_RemoveMember_DeletesTheRow()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid projectId;
        Guid developerId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var (userId, _, project) = await TestData.AddProjectAsync(db);
            projectId = project.Id;
            developerId = await TestData.AddUserAsync(db);
            project.AddMember(developerId, ProjectRole.Developer, userId, TestData.Now);
            await db.SaveChangesAsync();
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = (await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken))!;
            project.RemoveMember(developerId);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project_member")).ShouldBe(1);
    }

    [DockerFact]
    public async Task Repository_GetUnknownId_ReturnsNull()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        (await new ProjectRepository(db).GetAsync(Ids.New(), TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [DockerFact]
    public async Task Repository_Remove_DeletesTheProjectWithItsChildren()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ProjectRepository(db);
        repository.Remove((await repository.GetAsync(project.Id, TestContext.Current.CancellationToken))!);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project")).ShouldBe(0);
    }

    [DockerFact]
    public async Task TrackerConnectionRepository_RoundTripsAndRemoves()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);
        var repository = new TrackerConnectionRepository(db);
        var connection = Planner.Domain.Integrations.TrackerConnection.Create(
            owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "HTTPS://Demo.Local/", Planner.Domain.Integrations.AuthMode.None, "protected-{}", null, TestData.Now);

        repository.Add(connection);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await using (var other = PostgresFixture.CreateContext(connectionString))
        {
            var loaded = await new TrackerConnectionRepository(other).GetAsync(connection.Id, TestContext.Current.CancellationToken);
            loaded!.BaseUrl.ShouldBe("https://demo.local");
            loaded.Type.ShouldBe(Planner.Domain.Integrations.TrackerType.Fake);
            loaded.AuthMode.ShouldBe(Planner.Domain.Integrations.AuthMode.None);
            loaded.EncryptedCredentials.ShouldBe("protected-{}");
        }

        repository.Remove(connection);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        (await repository.GetAsync(connection.Id, TestContext.Current.CancellationToken)).ShouldBeNull();
    }
}

internal static class JsonAssert
{
    /// <summary>Structural JSON equality: object member order is irrelevant and numbers compare by value.</summary>
    public static void Equivalent(string expected, string actual)
    {
        using var expectedDocument = JsonDocument.Parse(expected);
        using var actualDocument = JsonDocument.Parse(actual);
        Compare(expectedDocument.RootElement, actualDocument.RootElement, "$");
    }

    private static void Compare(JsonElement expected, JsonElement actual, string path)
    {
        actual.ValueKind.ShouldBe(expected.ValueKind, path);
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                actual.EnumerateObject().Select(p => p.Name).Order().ShouldBe(expected.EnumerateObject().Select(p => p.Name).Order(), path);
                foreach (var property in expected.EnumerateObject())
                {
                    Compare(property.Value, actual.GetProperty(property.Name), $"{path}.{property.Name}");
                }

                break;
            case JsonValueKind.Array:
                actual.GetArrayLength().ShouldBe(expected.GetArrayLength(), path);
                var index = 0;
                foreach (var (left, right) in expected.EnumerateArray().Zip(actual.EnumerateArray()))
                {
                    Compare(left, right, $"{path}[{index++}]");
                }

                break;
            case JsonValueKind.Number:
                actual.GetDouble().ShouldBe(expected.GetDouble(), path);
                break;
            case JsonValueKind.String:
                actual.GetString().ShouldBe(expected.GetString(), path);
                break;
        }
    }
}
