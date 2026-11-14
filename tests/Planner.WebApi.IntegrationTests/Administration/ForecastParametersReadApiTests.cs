using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary><c>GET /projects/{id}/forecast-parameters</c>: who may read it, what it says, that its bounds are the ones <c>PATCH</c> enforces, and that it writes nothing.</summary>
[Collection(AdminTestGroup.Name)]
public class ForecastParametersReadApiTests(AdminFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Forbidden = "project.team_lead_required";
    private const string Path = "/forecast-parameters";

    private static readonly string[] BoundFields = ["min", "max", "minExclusive", "maxExclusive", "nullable", "mustBeLessThan", "mustNotExceed"];

    /// <summary>The values of a project (the nested <c>omega</c> of the project and of <c>/meta</c>) as the flat keys of the new answer.</summary>
    private static SortedDictionary<string, double?> Flatten(JsonElement nested)
    {
        var flat = new SortedDictionary<string, double?>(StringComparer.Ordinal);
        foreach (var property in nested.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var child in property.Value.EnumerateObject())
                {
                    flat[$"{property.Name}.{child.Name}"] = child.Value.GetDouble();
                }
            }
            else
            {
                flat[property.Name] = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetDouble();
            }
        }

        return flat;
    }

    private static SortedDictionary<string, double?> Values(JsonElement map)
        => new(map.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.ValueKind == JsonValueKind.Null ? (double?)null : property.Value.GetDouble()), StringComparer.Ordinal);

    private static string[] Keys(JsonElement map) => [.. map.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    /// <summary>A body for PATCH from flat keys: <c>omega.*</c> go inside <c>omega</c>.</summary>
    private static Dictionary<string, object?> Nested(IEnumerable<KeyValuePair<string, object?>> flat)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        var omega = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in flat)
        {
            if (key.StartsWith("omega.", StringComparison.Ordinal))
            {
                omega[key["omega.".Length..]] = value;
            }
            else
            {
                body[key] = value;
            }
        }

        if (omega.Count > 0)
        {
            body["omega"] = omega;
        }

        return body;
    }

    /// <summary>Whether the property of <see cref="ForecastParameters"/> behind the key is an integer (PATCH takes only whole numbers for it).</summary>
    private static bool IsInteger(string key)
    {
        if (key.StartsWith("omega.", StringComparison.Ordinal))
        {
            return false;
        }

        var property = typeof(ForecastParameters).GetProperty(char.ToUpperInvariant(key[0]) + key[1..])!;
        return (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) == typeof(int);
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

    private async Task<SyncWorld> NewWorldAsync() => await SyncWorld.SetUpAsync(fixture.Factory, "SMALL");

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
    public async Task Get_ReturnsEngineValuesDefaultsActiveKeysAndBounds_OnOneSetOfKeys()
    {
        var world = await NewWorldAsync();

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var root = answer.RootElement;

        root.EnumerateObject().Select(property => property.Name).ShouldBe(["engine", "parameters", "defaults", "activeInCurrentEngine", "bounds"]);

        // The engine and the defaults are those of /meta; the values are those of the project.
        using var meta = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/meta", null)).ExpectAsync(HttpStatusCode.OK);
        root.GetProperty("engine").GetString().ShouldBe(meta.RootElement.GetProperty("engine").GetString());
        Values(root.GetProperty("defaults")).ShouldBe(Flatten(meta.RootElement.GetProperty("forecastParameterDefaults")));

        using var project = await world.GetJsonAsync(string.Empty);
        Values(root.GetProperty("parameters")).ShouldBe(Flatten(project.RootElement.GetProperty("forecastParameters")));

        // One set of keys in all four maps: the 27 keys of the parameters, omega flattened as omega.<weight>.
        var keys = Keys(root.GetProperty("parameters"));
        keys.Length.ShouldBe(ForecastParameterRules.All.Count);
        keys.ShouldBe([.. ForecastParameterRules.All.Select(rule => rule.Key).Order(StringComparer.Ordinal)]);
        Keys(root.GetProperty("defaults")).ShouldBe(keys);
        Keys(root.GetProperty("activeInCurrentEngine")).ShouldBe(keys);
        Keys(root.GetProperty("bounds")).ShouldBe(keys);

        // Numbers are numbers; tauDays has a value in a fresh project; the booleans are booleans; every bound has the same fields.
        root.GetProperty("parameters").GetProperty("k").GetInt32().ShouldBe(10);
        root.GetProperty("parameters").GetProperty("tauDays").GetInt32().ShouldBe(365);
        root.GetProperty("activeInCurrentEngine").EnumerateObject().All(property => property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False).ShouldBeTrue();
        foreach (var bound in root.GetProperty("bounds").EnumerateObject())
        {
            bound.Value.EnumerateObject().Select(field => field.Name).ShouldBe(BoundFields, ignoreOrder: true, $"fields of {bound.Name}");
        }

        // The keys the current engine reads are the ones PATCH names as active (omega as a whole).
        var active = root.GetProperty("activeInCurrentEngine").EnumerateObject().Where(property => property.Value.GetBoolean())
            .Select(property => property.Name.Split('.')[0]).Distinct().Order(StringComparer.Ordinal).ToArray();
        using var patched = await (await world.SendAsync(HttpMethod.Patch, Path, new { })).ExpectAsync(HttpStatusCode.OK);
        active.ShouldBe([.. patched.RootElement.GetProperty("activeInCurrentEngine").EnumerateArray().Select(key => key.GetString()!).Order(StringComparer.Ordinal)]);
    }

    [DockerFact]
    public async Task Get_FollowsAnUpdate_ValuesChange_DefaultsStay_NoDecayIsNull()
    {
        var world = await NewWorldAsync();
        (await world.SendAsync(HttpMethod.Patch, Path, new { k = 5, tauDays = (int?)null, omega = new { text = 3 } })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var parameters = answer.RootElement.GetProperty("parameters");
        var defaults = answer.RootElement.GetProperty("defaults");

        parameters.GetProperty("k").GetInt32().ShouldBe(5);
        parameters.GetProperty("tauDays").ValueKind.ShouldBe(JsonValueKind.Null);
        parameters.GetProperty("omega.text").GetDouble().ShouldBe(3);
        parameters.GetProperty("omega.type").GetDouble().ShouldBe(1);
        defaults.GetProperty("k").GetInt32().ShouldBe(10);
        defaults.GetProperty("tauDays").GetInt32().ShouldBe(365);
        defaults.GetProperty("omega.text").GetDouble().ShouldBe(2);
        answer.RootElement.GetProperty("bounds").GetProperty("tauDays").GetProperty("nullable").GetBoolean().ShouldBeTrue();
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

        // Just outside the upper bound. A key that is bounded by another key (the minimum of the calibration) is refused with the code of
        // that rule and on its own; the others are all in one body (the window above its maximum would hide the relation, so it is left out).
        var related = bounds.Where(pair => pair.Value.GetProperty("mustNotExceed").ValueKind == JsonValueKind.String).Select(pair => pair.Key).ToArray();
        related.ShouldBe(["calibrationMin"]);

        var above = bounds.Where(pair => !related.Contains(pair.Key)).ToDictionary(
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

        var calibrationMax = bounds["calibrationMin"].GetProperty("max").GetInt64();
        await (await world.SendAsync(HttpMethod.Patch, Path, new { calibrationMin = calibrationMax + 1 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "calibrationMin", "must_not_exceed_window");
        bounds["calibrationMin"].GetProperty("mustNotExceed").GetString().ShouldBe("calibrationWindow");
    }

    [DockerFact]
    public async Task Get_Values_AreAcceptedByPatchAsTheyAre_AndChangeNothing()
    {
        var world = await NewWorldAsync();
        (await world.SendAsync(HttpMethod.Patch, Path, new { k = 6, tauDays = (int?)null, omega = new { text = 0.5 } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await SnapshotAsync(world);

        using var answer = await (await world.SendAsync(HttpMethod.Get, Path)).ExpectAsync(HttpStatusCode.OK);
        var current = answer.RootElement.GetProperty("parameters").EnumerateObject()
            .Select(property => new KeyValuePair<string, object?>(
                property.Name,
                property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetDouble()));

        // Sending back what was read (the keys nested as PATCH wants them) is a successful no-op: no version, no journal entry.
        (await world.SendAsync(HttpMethod.Patch, Path, Nested(current))).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await SnapshotAsync(world)).ShouldBe(before);
    }

    // ---- nothing is written

    /// <summary>What a write would change: the stored parameters, the versions, the version of the row itself (<c>xmin</c>) and the journal.</summary>
    private async Task<string[]> SnapshotAsync(SyncWorld world)
        => await fixture.Factory.QueryAsync(async db =>
        {
            var row = await db.Database.SqlQuery<string>(
                $"""
                 SELECT forecast_parameters::text || '|' || index_version || '|' || mapping_version || '|' || complexity_mapping_version || '|' || xmin::text || '|' || updated_at::text AS "Value"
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
