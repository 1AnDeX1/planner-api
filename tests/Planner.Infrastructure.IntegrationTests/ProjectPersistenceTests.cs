using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Common;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class ProjectPersistenceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Built = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);

    private static WorkCalendar CustomCalendar() => WorkCalendar.Create(
        "Europe/Kyiv",
        [1, 2, 3, 4, 5],
        [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(18, 0))],
        [new DateOnly(2026, 1, 1), new DateOnly(2026, 5, 1)]);

    private static ComplexityMapping CustomMapping() => ComplexityMapping.Create(
        ComplexitySource.Auto,
        Built,
        [new ComplexityRule(0, 1, 2), new ComplexityRule(2, 2, 4), new ComplexityRule(3, 5, 6)]);

    private async Task<(string ConnectionString, Guid ProjectId)> SaveCustomProjectAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        project.ChangeWorkCalendar(CustomCalendar(), TestData.Now);
        project.ChangeComplexityMapping(CustomMapping(), TestData.Now);
        project.ChangeForecastParameters(ForecastParameters.Default with { TauDays = null, K = 12, Omega = ForecastParameters.Default.Omega with { Text = 2.5 } }, TestData.Now);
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
        loaded.WorkCalendar.ShouldBe(CustomCalendar());
        loaded.ComplexityMapping.ShouldBe(CustomMapping());
        loaded.ForecastParameters.TauDays.ShouldBeNull();
        loaded.ForecastParameters.K.ShouldBe(12);
        loaded.ForecastParameters.Omega.Text.ShouldBe(2.5);
        loaded.ForecastParameters.Hash().ShouldNotBe(ForecastParameters.Default.Hash());
        loaded.EligibilitySettings.ShouldBe(EligibilitySettings.Default);
        loaded.TrackerSettings["sprintFieldId"].ShouldBe("customfield_10020");
        // Calendar, complexity mapping and parameters each bumped the index version once on top of its initial 1.
        (loaded.MappingVersion, loaded.ComplexityMappingVersion, loaded.IndexVersion).ShouldBe((2, 1, 4));
    }

    [DockerFact]
    public async Task WorkCalendar_IsStoredInTheDocumentedShape()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT work_calendar::text FROM planner.project WHERE id = @id", ("id", projectId));

        JsonAssert.Equivalent(
            """{ "timeZone": "Europe/Kyiv", "workDays": [1,2,3,4,5], "workHours": [{"from":"09:00","to":"18:00"}], "holidays": ["2026-01-01","2026-05-01"] }""",
            json!);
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
            """{ "minActiveMinutes": 10, "excludedResolutions": ["Won't Fix","Duplicate","Cannot Reproduce"] }""",
            json!);
    }

    [DockerFact]
    public async Task ForecastParameters_AreStoredWithEveryDocumentedKey()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT forecast_parameters::text FROM planner.project WHERE id = @id", ("id", project.Id));

        // docs/DATABASE.md, 4.3.1
        JsonAssert.Equivalent(
            """
            { "tauDays": 365, "kappa": 5, "k": 10,
              "omega": { "type": 1, "labels": 1, "components": 1, "complexity": 1, "text": 2 },
              "kernelMinBandwidth": 0.05, "nEffMin": 3, "nMin": 20, "wMax": 20, "nominalCoverage": 0.70,
              "calibrationWindow": 60, "calibrationMin": 20,
              "trustHighFrom": 0.6, "trustMediumFrom": 0.3, "riskMediumFrom": 0.3, "riskHighFrom": 0.6,
              "rhoDefault": 0.2, "rhoMinGroups": 5, "rhoWindow": 150, "mcRuns": 10000, "lambda": 0.3,
              "kMinGroup": 3, "minTypeCount": 3, "ridge": 1e-9 }
            """,
            json!);
    }

    [DockerFact]
    public async Task ForecastParameters_NullTauDays_IsStoredAsJsonNull()
    {
        var (connectionString, projectId) = await SaveCustomProjectAsync();

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT forecast_parameters::text FROM planner.project WHERE id = @id", ("id", projectId));

        using var document = JsonDocument.Parse(json!);
        document.RootElement.GetProperty("tauDays").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [DockerFact]
    public async Task TrackerSettings_DefaultToAnEmptyObject()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT tracker_settings::text FROM planner.project WHERE id = @id", ("id", project.Id));

        JsonAssert.Equivalent("{}", json!);
    }

    [DockerFact]
    public async Task ChangingAValueObject_IsDetectedAndPersisted()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        Guid projectId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            projectId = (await TestData.AddProjectAsync(db)).Project.Id;
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);
            project!.ChangeWorkCalendar(CustomCalendar(), TestData.Now.AddHours(1)).ShouldBeTrue();
            project.SetTrackerSettings(new Dictionary<string, string> { ["a"] = "b" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken);
            project!.WorkCalendar.Holidays.Count.ShouldBe(2);
            project.TrackerSettings["a"].ShouldBe("b");
            project.MappingVersion.ShouldBe(2);
            project.UpdatedAt.ShouldBe(TestData.Now.AddHours(1));
        }
    }

    [DockerFact]
    public async Task NotChangingAValueObject_IssuesNoUpdate()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        await using var second = PostgresFixture.CreateContext(connectionString);
        var loaded = await new ProjectRepository(second).GetAsync(project.Id, TestContext.Current.CancellationToken);

        loaded!.ChangeWorkCalendar(WorkCalendar.Default, TestData.Now).ShouldBeFalse();

        second.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task Repository_LoadsMembersAndStatuses_AndPersistsChildChanges()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        Guid projectId;
        Guid developerId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var (userId, _, project) = await TestData.AddProjectAsync(db);
            projectId = project.Id;
            developerId = await TestData.AddUserAsync(db);
            project.UpsertStatus("1", "To Do", TrackerCategory.ToDo, 0, true, StatusRole.NotCounted, TestData.Now);
            project.UpsertStatus("2", "In Progress", TrackerCategory.InProgress, 1, true, StatusRole.InWork, TestData.Now);
            project.AddMember(developerId, ProjectRole.Developer, userId, TestData.Now);
            await db.SaveChangesAsync();
        }

        // A tracked aggregate gains and changes children in one go: new rows must be inserted, existing ones updated.
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = (await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken))!;
            project.Members.Count.ShouldBe(2);
            project.Statuses.Count.ShouldBe(2);

            var todo = project.Statuses.Single(s => s.ExternalStatusId == "1");
            project.ApplyStatusRoles(new Dictionary<Guid, StatusRole> { [todo.Id] = StatusRole.Waiting }, TestData.Now.AddMinutes(1)).ShouldBeTrue();
            project.UpsertStatus("3", "Review", TrackerCategory.InProgress, 2, true, StatusRole.Waiting, TestData.Now.AddMinutes(1));
            project.UpsertStatus("2", "Doing", TrackerCategory.InProgress, 5, false, StatusRole.InWork, TestData.Now.AddMinutes(1));
            project.ChangeMemberRole(developerId, ProjectRole.TeamLead);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var project = (await new ProjectRepository(db).GetAsync(projectId, TestContext.Current.CancellationToken))!;
            project.Statuses.Count.ShouldBe(3);
            var todo = project.Statuses.Single(s => s.ExternalStatusId == "1");
            (todo.Role, todo.RoleSource).ShouldBe((StatusRole.Waiting, RoleSource.Confirmed));
            var doing = project.Statuses.Single(s => s.ExternalStatusId == "2");
            (doing.Name, doing.Position, doing.InWorkflow, doing.Role, doing.RoleSource).ShouldBe(("Doing", 5, false, StatusRole.InWork, RoleSource.Auto));
            project.Members.Single(m => m.UserId == developerId).Role.ShouldBe(ProjectRole.TeamLead);
        }
    }

    [DockerFact]
    public async Task Repository_RemoveMember_DeletesTheRow()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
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
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        (await new ProjectRepository(db).GetAsync(Ids.New(), TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [DockerFact]
    public async Task Repository_Remove_DeletesTheProjectWithItsChildren()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        project.UpsertStatus("1", "To Do", TrackerCategory.ToDo, 0, true, StatusRole.NotCounted, TestData.Now);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ProjectRepository(db);
        repository.Remove((await repository.GetAsync(project.Id, TestContext.Current.CancellationToken))!);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project")).ShouldBe(0);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project_status")).ShouldBe(0);
    }

    [DockerFact]
    public async Task TrackerConnectionRepository_RoundTripsAndRemoves()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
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
