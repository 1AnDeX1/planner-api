using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>
/// One application for the tests of plan 09 (administration of a project). Two imported copies of DEMO are kept for the scenarios that
/// need the real history (complexity, forecast parameters); the others make their own small projects.
/// </summary>
public sealed class AdminFixture : IAsyncLifetime
{
    internal SyncApiFactory Factory { get; } = new();

    /// <summary>DEMO, imported: the complexity mapping scenario changes it.</summary>
    internal SyncWorld Complexity { get; private set; } = null!;

    /// <summary>DEMO, imported: the forecast parameters scenario changes it.</summary>
    internal SyncWorld Parameters { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Complexity = await AdminSupport.ImportedAsync(Factory, "DEMO");
        Parameters = await AdminSupport.ImportedAsync(Factory, "DEMO");
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class AdminTestGroup : ICollectionFixture<AdminFixture>
{
    public const string Name = "administration";
}

internal static class AdminSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] ForecastComponents = ["export"];
    private static readonly string[] ForecastLabels = ["excel"];

    /// <summary>The names of the people-related properties no response of this plan may have.</summary>
    private static readonly string[] PeopleFields = ["personId", "primaryPersonId", "assignee", "assigneeId", "accountId", "externalAccountId", "trackerPersonId"];

    /// <summary>A project of the demo tracker whose history is imported, with the roles of its workflow confirmed (as the demo seed does).</summary>
    public static async Task<SyncWorld> ImportedAsync(SyncApiFactory factory, string projectKey)
    {
        var world = await SyncWorld.SetUpAsync(factory, projectKey);
        await ConfirmWorkflowRolesAsync(world);
        await world.StartSyncAcceptedAsync("full");
        return world;
    }

    public static async Task ConfirmWorkflowRolesAsync(SyncWorld world)
    {
        using var statuses = await world.GetJsonAsync("/statuses");
        var confirmations = statuses.RootElement.EnumerateArray()
            .Where(status => status.GetProperty("inWorkflow").GetBoolean())
            .Select(status => new { statusId = status.GetProperty("id").GetGuid(), role = status.GetProperty("suggestedRole").GetString() })
            .ToArray();

        var response = await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = confirmations });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Registers a user and makes them a member of the project through the API. Returns the user.</summary>
    public static async Task<Registered> AddMemberAsync(SyncWorld world, string role, string displayName = "Dan")
    {
        var user = await world.Client.RegisterAsync(displayName: displayName);
        var response = await world.SendAsync(HttpMethod.Post, "/members", new { email = user.Email, role });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return user;
    }

    public static Task<HttpResponseMessage> CreateForecastAsync(SyncWorld world, string? token = null)
        => world.SendAsync(
            HttpMethod.Post,
            "/forecasts",
            new
            {
                title = "Export reports to Excel for large projects",
                description = "Reports of big projects time out.",
                issueType = "story",
                components = ForecastComponents,
                labels = ForecastLabels,
                complexity = 5,
                userEstimateMinutes = 300,
            },
            token);

    public static async Task<string> BodyAsync(this HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    /// <summary>Expects <paramref name="status"/>; returns the body as JSON.</summary>
    public static async Task<JsonDocument> ExpectAsync(this HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.BodyAsync();
        response.StatusCode.ShouldBe(status, body);
        return JsonDocument.Parse(body);
    }

    /// <summary>Expects a problem response with the status and <c>code</c>; with <paramref name="field"/> also that field's error code.</summary>
    public static async Task AssertProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string code, string? field = null, string? fieldCode = null)
    {
        var body = await response.BodyAsync();
        response.StatusCode.ShouldBe(status, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("code").GetString().ShouldBe(code, body);

        if (field is not null)
        {
            json.RootElement.TryGetProperty("errors", out var errors).ShouldBeTrue(body);
            errors.TryGetProperty(field, out var codes).ShouldBeTrue($"no error for '{field}' in {body}");
            codes.EnumerateArray().Select(item => item.GetString()).ShouldContain(fieldCode, body);
        }
    }

    /// <summary>Every property name of the JSON, at any depth.</summary>
    public static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var nested in PropertyNames(property.Value))
                    {
                        yield return nested;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var nested in PropertyNames(item))
                    {
                        yield return nested;
                    }
                }

                break;
        }
    }

    /// <summary>Nothing in the response identifies who worked on an issue (privacy: the performer is never returned).</summary>
    public static void ShouldNotExposePeople(JsonDocument json)
        => PropertyNames(json.RootElement).Intersect(PeopleFields, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty();

    /// <summary>The rows the project has in every table that refers to it (directly or through an issue, a prediction).</summary>
    public static async Task<SortedDictionary<string, int>> RowCountsAsync(SyncApiFactory factory, Guid projectId)
        => await factory.QueryAsync(async db =>
        {
            async Task<int> Count(FormattableString sql) => await db.Database.SqlQuery<int>(sql).SingleAsync(Ct);

            return new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["issue"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.issue WHERE project_id = {projectId}"),
                ["issue_features"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.issue_features f JOIN planner.issue i ON i.id = f.issue_id WHERE i.project_id = {projectId}"),
                ["status_interval"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.status_interval s JOIN planner.issue i ON i.id = s.issue_id WHERE i.project_id = {projectId}"),
                ["issue_raw_history"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.issue_raw_history h JOIN planner.issue i ON i.id = h.issue_id WHERE i.project_id = {projectId}"),
                ["sync_run"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.sync_run WHERE project_id = {projectId}"),
                ["prediction"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.prediction WHERE project_id = {projectId}"),
                ["prediction_analog"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.prediction_analog a JOIN planner.prediction p ON p.id = a.prediction_id WHERE p.project_id = {projectId}"),
                ["project_member"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.project_member WHERE project_id = {projectId}"),
                ["project_status"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.project_status WHERE project_id = {projectId}"),
                ["project"] = await Count($"SELECT count(*)::int AS \"Value\" FROM planner.project WHERE id = {projectId}"),
            };
        });

    public static Task<(int Complexity, int Index, int Mapping)> VersionsAsync(SyncApiFactory factory, Guid projectId)
        => factory.QueryAsync(async db =>
        {
            var row = await db.Projects.AsNoTracking()
                .Where(project => project.Id == projectId)
                .Select(project => new { project.ComplexityMappingVersion, project.IndexVersion, project.MappingVersion })
                .SingleAsync(Ct);
            return (row.ComplexityMappingVersion, row.IndexVersion, row.MappingVersion);
        });

    public static string Camel(ProjectRole role) => ImportedDemoFixture.CamelCase(role);
}
