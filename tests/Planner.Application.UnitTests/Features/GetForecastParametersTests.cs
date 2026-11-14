using System.Globalization;
using System.Text.Json;
using Planner.Application.Features.Meta;
using Planner.Application.Features.Projects;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// <c>GET /projects/{id}/forecast-parameters</c>: the values, defaults, engine and bounds a settings screen shows. Who may call it is covered
/// with the other administrative functions in <see cref="ProjectAdministrationTests"/>.
/// </summary>
public class GetForecastParametersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TrackerWorld World, Project Project) LedProject()
    {
        var world = new TrackerWorld();
        return (world, world.AddProject(world.AddConnection()));
    }

    private static ForecastParametersPatch Patch(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new ForecastParametersPatch(document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone()));
    }

    private static async Task<ForecastParametersSettingsDto> ReadAsync(TrackerWorld world, Project project, ForecastingOptions? options = null)
    {
        var result = await world.GetForecastParameters(options).HandleAsync(new GetForecastParametersQuery(project.Id), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    /// <summary>The body of a PATCH that sets <paramref name="key"/> (<c>omega.text</c> goes inside <c>omega</c>) to a literal JSON value.</summary>
    private static string PatchBody(string key, string literal)
        => key.StartsWith("omega.", StringComparison.Ordinal)
            ? "{\"omega\":{\"" + key["omega.".Length..] + "\":" + literal + "}}"
            : "{\"" + key + "\":" + literal + "}";

    /// <summary>The errors on <paramref name="key"/> of a PATCH that sets it to <paramref name="literal"/> on a fresh project with the defaults.</summary>
    private static async Task<string[]> PatchErrorsAsync(string key, string literal)
    {
        var (world, project) = LedProject();
        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(PatchBody(key, literal))), Ct);

        return result.IsSuccess ? [] : result.Error!.FieldErrors!.GetValueOrDefault(key) ?? [];
    }

    private static async Task<bool> PatchIsAcceptedAsync(string key, string literal)
    {
        var (world, project) = LedProject();
        return (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(PatchBody(key, literal))), Ct)).IsSuccess;
    }

    /// <summary>Whether the property of <see cref="ForecastParameters"/> behind the key is an integer (a PATCH takes only whole numbers for it).</summary>
    private static bool IsInteger(string key)
    {
        if (key.StartsWith("omega.", StringComparison.Ordinal))
        {
            return false;
        }

        var property = typeof(ForecastParameters).GetProperty(char.ToUpperInvariant(key[0]) + key[1..])!;
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return type == typeof(int);
    }

    private static string Literal(double value, bool integer)
        => integer ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture);

    public static TheoryData<string> Keys()
    {
        var keys = new TheoryData<string>();
        foreach (var rule in ForecastParameterRules.All)
        {
            keys.Add(rule.Key);
        }

        return keys;
    }

    // ---- the shape

    [Fact]
    public async Task Get_AFreshProject_ReturnsTheDefaultsAsTheCurrentValues_OnTheSameKeysInEveryMap()
    {
        var (world, project) = LedProject();

        var dto = await ReadAsync(world, project);

        var keys = ForecastParameterRules.All.Select(rule => rule.Key).ToArray();
        dto.Engine.ShouldBe("simple");
        dto.Parameters.Keys.ShouldBe(keys);
        dto.Defaults.Keys.ShouldBe(keys);
        dto.ActiveInCurrentEngine.Keys.ShouldBe(keys);
        dto.Bounds.Keys.ShouldBe(keys);
        dto.Parameters.ShouldBe(dto.Defaults);
        dto.Parameters["tauDays"].ShouldBe(365);
        dto.Parameters["k"].ShouldBe(10);
        dto.Parameters["omega.text"].ShouldBe(2);
        dto.Parameters["ridge"].ShouldBe(1e-9);
    }

    [Fact]
    public async Task Get_AfterAnUpdate_ShowsTheStoredValues_AndKeepsTheDefaults()
    {
        var (world, project) = LedProject();
        (await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"k":5,"tauDays":null,"omega":{"text":3},"calibrationMin":30}""")), Ct)).IsSuccess.ShouldBeTrue();

        var dto = await ReadAsync(world, project);

        dto.Parameters["k"].ShouldBe(5);
        dto.Parameters["tauDays"].ShouldBeNull("no decay is null, not 0");
        dto.Parameters["omega.text"].ShouldBe(3);
        dto.Parameters["omega.type"].ShouldBe(1);
        dto.Parameters["calibrationMin"].ShouldBe(30);
        dto.Defaults["k"].ShouldBe(10);
        dto.Defaults["tauDays"].ShouldBe(365);
        dto.Defaults["omega.text"].ShouldBe(2);
        dto.Defaults["calibrationMin"].ShouldBe(20);
    }

    [Fact]
    public async Task Get_Engine_IsTheConfiguredOne()
    {
        var (world, project) = LedProject();

        (await ReadAsync(world, project, new ForecastingOptions { Engine = "later-engine" })).Engine.ShouldBe("later-engine");
    }

    [Fact]
    public async Task Get_ActiveInCurrentEngine_IsPerKey_AndOmegaCoversItsWeights()
    {
        var (world, project) = LedProject();

        var dto = await ReadAsync(world, project);

        dto.ActiveInCurrentEngine.Where(pair => pair.Value).Select(pair => pair.Key).ShouldBe(
            ["k", "omega.type", "omega.labels", "omega.components", "omega.complexity", "omega.text", "nMin", "wMax", "riskMediumFrom", "riskHighFrom"],
            ignoreOrder: true);
        dto.ActiveInCurrentEngine["kappa"].ShouldBeFalse();
        dto.ActiveInCurrentEngine["tauDays"].ShouldBeFalse();

        // The list PATCH answers with names the same keys (omega as a whole).
        var patched = (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("{}")), Ct)).Value;
        patched.ActiveInCurrentEngine.ShouldBe(
            dto.ActiveInCurrentEngine.Where(pair => pair.Value).Select(pair => pair.Key.Split('.')[0]).Distinct(),
            ignoreOrder: true);
    }

    [Fact]
    public async Task Get_Bounds_AreTheDocumentedOnes()
    {
        var (world, project) = LedProject();

        var bounds = (await ReadAsync(world, project)).Bounds;

        bounds["k"].ShouldBe(new ParameterBoundsDto(3, 50, false, false, false, null, null));
        bounds["tauDays"].ShouldBe(new ParameterBoundsDto(7, 3650, false, false, true, null, null));
        bounds["omega.type"].ShouldBe(new ParameterBoundsDto(0, 10, true, false, false, null, null));
        bounds["trustMediumFrom"].ShouldBe(new ParameterBoundsDto(0, 1, true, true, false, "trustHighFrom", null));
        bounds["calibrationMin"].ShouldBe(new ParameterBoundsDto(5, 1000, false, false, false, null, "calibrationWindow"));
    }

    // ---- the same rules as PATCH

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Get_Bounds_AreWhatPatchEnforces(string key)
    {
        var (world, project) = LedProject();
        var bounds = (await ReadAsync(world, project)).Bounds[key];
        var integer = IsInteger(key);

        var belowMin = bounds.MinExclusive ? bounds.Min : integer ? bounds.Min - 1 : Math.BitDecrement(bounds.Min);
        var aboveMax = bounds.MaxExclusive ? bounds.Max : integer ? bounds.Max + 1 : Math.BitIncrement(bounds.Max);
        var atMin = bounds.MinExclusive ? Math.BitIncrement(bounds.Min) : bounds.Min;
        var atMax = bounds.MaxExclusive ? Math.BitDecrement(bounds.Max) : bounds.Max;

        // Outside: refused on the key itself. (The upper side of a key with `mustNotExceed` is the relation's, with its own code.)
        (await PatchErrorsAsync(key, Literal(belowMin, integer))).ShouldContain("out_of_range", $"{key} below {bounds.Min}");
        (await PatchErrorsAsync(key, Literal(aboveMax, integer))).ShouldContain(
            bounds.MustNotExceed is null ? "out_of_range" : "must_not_exceed_window",
            $"{key} above {bounds.Max}");

        // On the edge that belongs to the interval, and just inside the one that does not: not refused as out of range.
        (await PatchErrorsAsync(key, Literal(atMin, integer))).ShouldNotContain("out_of_range", $"{key} at {atMin}");
        (await PatchErrorsAsync(key, Literal(atMax, integer))).ShouldNotContain("out_of_range", $"{key} at {atMax}");

        // A key that no other key is compared with is simply accepted at both edges.
        var related = ForecastParameterRules.All
            .SelectMany(rule => new[] { rule.MustBeLessThan, rule.MustNotExceed }.OfType<string>().Select(other => (rule.Key, other)))
            .SelectMany(pair => new[] { pair.Key, pair.other })
            .ToHashSet();
        if (!related.Contains(key))
        {
            (await PatchIsAcceptedAsync(key, Literal(atMin, integer))).ShouldBeTrue($"{key} at {atMin} is valid");
            (await PatchIsAcceptedAsync(key, Literal(atMax, integer))).ShouldBeTrue($"{key} at {atMax} is valid");
        }
    }

    [Fact]
    public async Task Get_Nullable_IsTheKeysPatchAcceptsNullFor()
    {
        var (world, project) = LedProject();
        var bounds = (await ReadAsync(world, project)).Bounds;

        foreach (var (key, bound) in bounds)
        {
            var errors = await PatchErrorsAsync(key, "null");

            if (bound.Nullable)
            {
                (await PatchIsAcceptedAsync(key, "null")).ShouldBeTrue($"{key} may be null");
            }
            else
            {
                errors.ShouldBe(["invalid"], $"{key} may not be null");
            }
        }

        bounds.Where(pair => pair.Value.Nullable).Select(pair => pair.Key).ShouldBe(["tauDays"]);
    }

    [Fact]
    public async Task Get_Relations_AreTheCrossFieldRulesOfPatch()
    {
        var (world, project) = LedProject();
        var bounds = (await ReadAsync(world, project)).Bounds;

        bounds.Where(pair => pair.Value.MustBeLessThan is not null).Select(pair => (pair.Key, pair.Value.MustBeLessThan)).ShouldBe(
            [("trustMediumFrom", "trustHighFrom"), ("riskMediumFrom", "riskHighFrom")]);
        bounds.Where(pair => pair.Value.MustNotExceed is not null).Select(pair => (pair.Key, pair.Value.MustNotExceed)).ShouldBe(
            [("calibrationMin", "calibrationWindow")]);

        // Equal values break a "less than"; the same value is fine for a "must not exceed".
        (await PatchErrorsAsync("trustMediumFrom", "0.6")).ShouldBe(["must_be_less_than_high"]);
        (await PatchErrorsAsync("riskMediumFrom", "0.6")).ShouldBe(["must_be_less_than_high"]);
        (await PatchErrorsAsync("calibrationMin", "60")).ShouldBeEmpty();
        (await PatchErrorsAsync("calibrationMin", "61")).ShouldBe(["must_not_exceed_window"]);
    }

    // ---- nothing is written

    [Fact]
    public async Task Get_ChangesNothing_AndRecordsNothing()
    {
        var (world, project) = LedProject();
        var parameters = project.ForecastParameters;
        var versions = (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt);
        world.Time.Advance(TimeSpan.FromHours(1));

        await ReadAsync(world, project);
        await ReadAsync(world, project);

        project.ForecastParameters.ShouldBe(parameters);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt).ShouldBe(versions);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_Twice_GivesTheSameAnswer()
    {
        var (world, project) = LedProject();

        var first = await ReadAsync(world, project);
        var second = await ReadAsync(world, project);

        JsonSerializer.Serialize(second).ShouldBe(JsonSerializer.Serialize(first));
    }
}
