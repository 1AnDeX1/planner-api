using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary><c>GET /projects/{id}/forecast-parameters</c>: who may read it, what it says, that its bounds are the ones <c>PATCH</c> enforces, and that it writes nothing.</summary>
[Collection(AdminTestGroup.Name)]
[Trait("UC", "UC-09")]
public class ForecastParametersReadApiTests
{
    private readonly AdminFixture _fixture;

    public ForecastParametersReadApiTests(AdminFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Forbidden = "project.team_lead_required";
    private const string Path = "/forecast-parameters";

    private static readonly string[] BoundFields = ["min", "max", "minExclusive", "maxExclusive", "mustBeLessThan"];

    /// <summary>The numeric values of a project (the project and <c>/meta</c> show them next to <c>textMode</c>, which is not a number) as the keys of the answer.</summary>
    private static SortedDictionary<string, double?> Flatten(JsonElement parameters)
    {
        var flat = new SortedDictionary<string, double?>(StringComparer.Ordinal);
        foreach (var property in parameters.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.Number))
        {
            flat[property.Name] = property.Value.GetDouble();
        }

        return flat;
    }

    private static SortedDictionary<string, double?> Values(JsonElement map)
        => new(map.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.ValueKind == JsonValueKind.Null ? (double?)null : property.Value.GetDouble()), StringComparer.Ordinal);

    private static string[] Keys(JsonElement map) => [.. map.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    /// <summary>A body for PATCH from the keys of the answer.</summary>
    private static Dictionary<string, object?> Nested(IEnumerable<KeyValuePair<string, object?>> flat)
        => new(flat, StringComparer.Ordinal);

    /// <summary>Whether the property of <see cref="ForecastParameters"/> behind the key is an integer (PATCH takes only whole numbers for it).</summary>
    private static bool IsInteger(string key)
    {
        var property = typeof(ForecastParameters).GetProperty(char.ToUpperInvariant(key[0]) + key[1..])!;
        return property.PropertyType == typeof(int) || property.PropertyType == typeof(long);
    }

    /// <summary>The value just outside one side of a bound: the edge itself when the bound is exclusive, else one step beyond it (whole numbers for integers).</summary>
    private static double Outside(JsonElement bound, bool lower, bool integer)
    {
        var edge = bound.GetProperty(lower ? "min" : "max").GetDouble();
        if (bound.GetProperty(lower ? "minExclusive" : "maxExclusive").GetBoolean())
        {
            return edge;
        }

        if (integer)
        {
            return lower ? edge - 1 : edge + 1;
        }

        return lower ? Math.BitDecrement(edge) : Math.BitIncrement(edge);
    }

    private async Task<SyncWorld> NewWorldAsync() => await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");

    // ---- who may read it

    [DockerFact]
    public async Task Get_OnlyATeamLeadOfTheProjectMayRead_OthersLearnNothing()
    {
        var world = await NewWorldAsync();
        var developer = await AdminSupport.AddMemberAsync(world, "developer");
        var stranger = await world.Client.RegisterAsync();
        var url = $"/api/v1/projects/{world.ProjectId}{Path}";

        (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, url, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await (await world.SendAsync(HttpMethod.Get, Path, null, developer.AccessToken)).AssertProblemAsync(HttpStatusCode.Forbidden, Forbidden);
        await (await world.SendAsync(HttpMethod.Get, Path, null, stranger.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"/api/v1/projects/{Guid.NewGuid()}{Path}", world.Token))
            .AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");

        // The team lead of another project is a stranger here.
        var other = await NewWorldAsync();
        await (await world.SendAsync(HttpMethod.Get, Path, null, other.Token)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");

        // The same user answers differently once their role changes: a developer made team lead may read, a team lead made developer may not.
        (await world.SendAsync(HttpMethod.Put, $"/members/{developer.UserId}", new { role = "teamLead" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Get, Path, null, developer.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Put, $"/members/{developer.UserId}", new { role = "developer" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await (await world.SendAsync(HttpMethod.Get, Path, null, developer.AccessToken)).AssertProblemAsync(HttpStatusCode.Forbidden, Forbidden);
    }

    // ---- the shape

    [DockerFact]
    public async Task Get_ReturnsEngineValuesDefaultsBoundsAndTheTextMode_OnOneSetOfKeys()
    {
        var world = await NewWorldAsync();

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var root = answer.RootElement;

        root.EnumerateObject().Select(property => property.Name).ShouldBe(
            ["engine", "parameters", "defaults", "bounds", "textMode", "defaultTextMode", "availableTextModes", "textIndex"]);

        // The engine and the defaults are those of /meta; the values are those of the project.
        using var meta = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/meta", null)).ExpectAsync(HttpStatusCode.OK);
        root.GetProperty("engine").GetString().ShouldBe("cluster");
        root.GetProperty("engine").GetString().ShouldBe(meta.RootElement.GetProperty("engine").GetString());
        Values(root.GetProperty("defaults")).ShouldBe(Flatten(meta.RootElement.GetProperty("forecastParameterDefaults")));

        using var project = await world.GetJsonAsync(string.Empty);
        Values(root.GetProperty("parameters")).ShouldBe(Flatten(project.RootElement.GetProperty("forecastParameters")));

        // One set of keys in the three maps: the numeric keys of the parameters.
        var keys = Keys(root.GetProperty("parameters"));
        keys.Length.ShouldBe(ForecastParameterRules.All.Count);
        keys.ShouldBe([.. ForecastParameterRules.All.Select(rule => rule.Key).Order(StringComparer.Ordinal)]);
        Keys(root.GetProperty("defaults")).ShouldBe(keys);
        Keys(root.GetProperty("bounds")).ShouldBe(keys);

        // Numbers are numbers; every bound has the same fields.
        root.GetProperty("parameters").GetProperty("nMin").GetInt32().ShouldBe(5);
        root.GetProperty("parameters").GetProperty("alphaText").GetDouble().ShouldBe(0.6);
        root.GetProperty("parameters").GetProperty("seed").GetInt64().ShouldBe(42);
        foreach (var bound in root.GetProperty("bounds").EnumerateObject())
        {
            bound.Value.EnumerateObject().Select(field => field.Name).ShouldBe(BoundFields, ignoreOrder: true, $"fields of {bound.Name}");
        }

        // The text mode: words by default, claude only when the server has a key (the tests run without one).
        root.GetProperty("textMode").GetString().ShouldBe("words");
        root.GetProperty("defaultTextMode").GetString().ShouldBe("words");
        root.GetProperty("availableTextModes").EnumerateArray().Select(mode => mode.GetString()).ShouldBe(["words"]);
        meta.RootElement.GetProperty("availableTextModes").EnumerateArray().Select(mode => mode.GetString()).ShouldBe(["words"]);
        var index = root.GetProperty("textIndex");
        index.GetProperty("mode").GetString().ShouldBe("words");
        index.GetProperty("extracted").GetInt32().ShouldBe(0);
        index.GetProperty("eligible").GetInt32().ShouldBe(0, "this project has not been imported yet");

        // PATCH answers with the whole set of the parameters, the text mode included.
        using var patched = await (await world.SendAsync(HttpMethod.Patch, Path, new { })).ExpectAsync(HttpStatusCode.OK);
        patched.RootElement.GetProperty("textMode").GetString().ShouldBe("words");
        patched.RootElement.TryGetProperty("activeInCurrentEngine", out _).ShouldBeFalse("every key of the cluster method is in use");
    }

    [DockerFact]
    public async Task Get_FollowsAnUpdate_ValuesChange_DefaultsStay()
    {
        var world = await NewWorldAsync();
        (await world.SendAsync(HttpMethod.Patch, Path, new { nMin = 8, sMin = 0.3, seed = -7 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var parameters = answer.RootElement.GetProperty("parameters");
        var defaults = answer.RootElement.GetProperty("defaults");

        parameters.GetProperty("nMin").GetInt32().ShouldBe(8);
        parameters.GetProperty("sMin").GetDouble().ShouldBe(0.3);
        parameters.GetProperty("seed").GetInt64().ShouldBe(-7);
        parameters.GetProperty("alphaText").GetDouble().ShouldBe(0.6);
        defaults.GetProperty("nMin").GetInt32().ShouldBe(5);
        defaults.GetProperty("sMin").GetDouble().ShouldBe(0.2);
        defaults.GetProperty("seed").GetInt64().ShouldBe(42);
    }

    [DockerFact]
    public async Task Patch_TextModeClaude_WithoutAKeyOnTheServer_IsRefused()
    {
        var world = await NewWorldAsync();

        await (await world.SendAsync(HttpMethod.Patch, Path, new { textMode = "claude" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "project.text_mode_unavailable", "textMode", "unavailable");

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        answer.RootElement.GetProperty("textMode").GetString().ShouldBe("words");
    }

    // ---- the same rules as PATCH

    [DockerFact]
    public async Task Get_Bounds_AreWhatPatchRefuses_OutsideEveryKey()
    {
        var world = await NewWorldAsync();
        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var bounds = answer.RootElement.GetProperty("bounds").EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        var integerKeys = bounds.Keys.Where(IsInteger).ToHashSet(StringComparer.Ordinal);

        // Just outside the lower bound, for every key at once: every key is refused on its own field.
        var below = bounds.ToDictionary(
            pair => pair.Key,
            pair => (object?)Outside(pair.Value, lower: true, integerKeys.Contains(pair.Key)));
        using (var refused = await (await world.SendAsync(HttpMethod.Patch, Path, Nested(below))).ExpectAsync(HttpStatusCode.BadRequest))
        {
            var errors = refused.RootElement.GetProperty("errors");
            foreach (var key in bounds.Keys)
            {
                errors.TryGetProperty(key, out var codes).ShouldBeTrue($"{key} just below its minimum must be refused: {refused.RootElement.GetRawText()}");
                codes.EnumerateArray().Select(code => code.GetString()).ShouldContain("out_of_range", key);
            }
        }

        // Just outside the upper bound.
        var above = bounds.ToDictionary(
            pair => pair.Key,
            pair => (object?)Outside(pair.Value, lower: false, integerKeys.Contains(pair.Key)));
        using (var refused = await (await world.SendAsync(HttpMethod.Patch, Path, Nested(above))).ExpectAsync(HttpStatusCode.BadRequest))
        {
            var errors = refused.RootElement.GetProperty("errors");
            foreach (var key in above.Keys)
            {
                errors.TryGetProperty(key, out var codes).ShouldBeTrue($"{key} just above its maximum must be refused: {refused.RootElement.GetRawText()}");
                codes.EnumerateArray().Select(code => code.GetString()).ShouldContain("out_of_range", key);
            }
        }

        // The relation: the medium risk threshold must stay below the high one.
        bounds.Where(pair => pair.Value.GetProperty("mustBeLessThan").ValueKind == JsonValueKind.String).Select(pair => (pair.Key, pair.Value.GetProperty("mustBeLessThan").GetString()))
            .ShouldBe([("riskMediumFrom", "riskHighFrom")]);
        await (await world.SendAsync(HttpMethod.Patch, Path, new { riskMediumFrom = 0.6 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "riskMediumFrom", "must_be_less_than_high");
        await (await world.SendAsync(HttpMethod.Patch, Path, new { alphaText = 0.5 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "alphaText", "must_sum_to_one");
    }

    [DockerFact]
    public async Task Get_Values_AreAcceptedByPatchAsTheyAre_AndChangeNothing()
    {
        var world = await NewWorldAsync();
        (await world.SendAsync(HttpMethod.Patch, Path, new { nMin = 6, sMin = 0.3 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await SnapshotAsync(world);

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var current = answer.RootElement.GetProperty("parameters").EnumerateObject()
            .Select(property => new KeyValuePair<string, object?>(
                property.Name,
                property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetDouble()));

        // Sending back what was read is a successful no-op: no version, no journal entry.
        (await world.SendAsync(HttpMethod.Patch, Path, Nested(current))).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await SnapshotAsync(world)).ShouldBe(before);
    }

    // ---- nothing is written

    /// <summary>What a write would change: the stored parameters, the versions, the version of the row itself (<c>xmin</c>) and the journal.</summary>
    private async Task<string[]> SnapshotAsync(SyncWorld world)
        => await _fixture.Factory.QueryAsync(async db =>
        {
            var row = await db.Database.SqlQuery<string>(
                $"""
                 SELECT forecast_parameters::text || '|' || index_version || '|' || complexity_mapping_version || '|' || xmin::text || '|' || updated_at::text AS "Value"
                 FROM planner.project WHERE id = {world.ProjectId}
                 """).SingleAsync(Ct);
            var journal = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM planner.audit_log WHERE project_id = {world.ProjectId}").SingleAsync(Ct);
            return new[] { row, journal.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        });

    [DockerFact]
    public async Task Get_WritesNothing_WhetherAllowedOrRefused()
    {
        var world = await NewWorldAsync();
        var developer = await AdminSupport.AddMemberAsync(world, "developer");
        var stranger = await world.Client.RegisterAsync();
        (await world.SendAsync(HttpMethod.Patch, Path, new { nMin = 30 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await SnapshotAsync(world);

        // Allowed, repeated ...
        for (var i = 0; i < 3; i++)
        {
            (await world.SendAsync(HttpMethod.Get, Path)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // ... and refused, as developer, as stranger, without a token.
        (await world.SendAsync(HttpMethod.Get, Path, null, developer.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.SendAsync(HttpMethod.Get, Path, null, stranger.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"/api/v1/projects/{world.ProjectId}{Path}", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await SnapshotAsync(world)).ShouldBe(before);

        // The journal still says only what was done: the creation, the member, the one change. Reading is not an event.
        using var audit = await world.GetJsonAsync("/audit?pageSize=100");
        audit.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString())
            .ShouldBe(["parameters.changed", "member.added", "project.created"]);
    }

    [DockerFact]
    public async Task Get_Answer_IsTheSameEveryTime()
    {
        var world = await NewWorldAsync();

        var first = await (await world.SendAsync(HttpMethod.Get, Path)).BodyAsync();
        var second = await (await world.SendAsync(HttpMethod.Get, Path)).BodyAsync();

        second.ShouldBe(first);
    }
}
