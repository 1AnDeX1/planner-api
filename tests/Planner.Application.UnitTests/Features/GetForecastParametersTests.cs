using System.Globalization;
using System.Text.Json;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Features.Meta;
using Planner.Application.Features.Projects;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// <c>GET /projects/{id}/forecast-parameters</c>: the values, defaults, engine and bounds a settings screen shows, and the text mode with the
/// state of the index of concepts. Who may call it is covered with the other administrative functions in <see cref="ProjectAdministrationTests"/>.
/// </summary>
[Trait("UC", "UC-09")]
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

    private static string PatchBody(string key, string literal) => "{\"" + key + "\":" + literal + "}";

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

    /// <summary>Whether the property of <see cref="ForecastParameters"/> behind the key is a whole number (a PATCH takes only whole numbers for it).</summary>
    private static bool IsInteger(string key)
    {
        var property = typeof(ForecastParameters).GetProperty(char.ToUpperInvariant(key[0]) + key[1..])!;
        return property.PropertyType == typeof(int) || property.PropertyType == typeof(long);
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
        dto.Engine.ShouldBe("cluster");
        dto.Parameters.Keys.ShouldBe(keys);
        dto.Defaults.Keys.ShouldBe(keys);
        dto.Bounds.Keys.ShouldBe(keys);
        dto.Parameters.ShouldBe(dto.Defaults);
        dto.Parameters["nMin"].ShouldBe(5);
        dto.Parameters["alphaText"].ShouldBe(0.6);
        dto.Parameters["seed"].ShouldBe(42);
        dto.TextMode.ShouldBe("words");
        dto.DefaultTextMode.ShouldBe("words");
    }

    [Fact]
    public async Task Get_AfterAnUpdate_ShowsTheStoredValues_AndKeepsTheDefaults()
    {
        var (world, project) = LedProject();
        (await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"nMin":8,"sMin":0.3,"seed":7}""")), Ct)).IsSuccess.ShouldBeTrue();

        var dto = await ReadAsync(world, project);

        dto.Parameters["nMin"].ShouldBe(8);
        dto.Parameters["sMin"].ShouldBe(0.3);
        dto.Parameters["seed"].ShouldBe(7);
        dto.Parameters["alphaText"].ShouldBe(0.6);
        dto.Defaults["nMin"].ShouldBe(5);
        dto.Defaults["sMin"].ShouldBe(0.2);
        dto.Defaults["seed"].ShouldBe(42);
    }

    [Fact]
    public async Task Get_Engine_IsTheConfiguredOne()
    {
        var (world, project) = LedProject();

        (await ReadAsync(world, project, new ForecastingOptions { Engine = "later-engine" })).Engine.ShouldBe("later-engine");
    }

    [Fact]
    public async Task Get_Bounds_AreTheDocumentedOnes()
    {
        var (world, project) = LedProject();

        var bounds = (await ReadAsync(world, project)).Bounds;

        bounds["nMin"].ShouldBe(new ParameterBoundsDto(3, 500, false, false, null));
        bounds["sMin"].ShouldBe(new ParameterBoundsDto(0, 1, false, false, null));
        bounds["epsBorder"].ShouldBe(new ParameterBoundsDto(0, 0.5, false, false, null));
        bounds["riskMediumFrom"].ShouldBe(new ParameterBoundsDto(0, 1, true, true, "riskHighFrom"));
        bounds["seed"].ShouldBe(new ParameterBoundsDto(-9007199254740991, 9007199254740991, false, false, null));
    }

    // ---- the text mode and the index of concepts

    [Fact]
    public async Task Get_TextMode_AvailableModes_FollowTheKey_AndTheIndexShowsTheCounts()
    {
        var (world, project) = LedProject();
        world.ConceptIndex.Counts = new ConceptIndexCounts(250, 640);

        var withoutKey = await ReadAsync(world, project);
        withoutKey.AvailableTextModes.ShouldBe(["words"]);
        withoutKey.TextIndex.ShouldBe(new TextIndexDto("words", 250, 640));

        world.Concepts.IsConfigured = true;
        (await ReadAsync(world, project)).AvailableTextModes.ShouldBe(["words", "claude"]);
    }

    [Fact]
    public async Task Patch_TextModeClaudeWithoutAKey_IsRefused_AndNothingChanges()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"textMode":"claude"}""")), Ct);

        result.Error!.Code.ShouldBe("project.text_mode_unavailable");
        result.Error.FieldErrors!["textMode"].ShouldBe(["unavailable"]);
        project.ForecastParameters.TextMode.ShouldBe(TextMode.Words);
        world.ConceptScheduler.Requested.ShouldBeEmpty();
    }

    [Fact]
    public async Task Patch_AChange_AsksForTheModelToBeBuilt_ASameValueOrARejectionDoesNot()
    {
        var (world, project) = LedProject();

        (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"nCl":12}""")), Ct)).IsSuccess.ShouldBeTrue();
        world.ModelWarmer.Requested.ShouldBe([project.Id]);

        (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"nCl":12}""")), Ct)).IsSuccess.ShouldBeTrue();
        (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"nCl":1}""")), Ct)).IsFailure.ShouldBeTrue();
        world.ModelWarmer.Requested.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Patch_TextModeClaudeWithAKey_SwitchesAndStartsTheExtraction()
    {
        var (world, project) = LedProject();
        world.Concepts.IsConfigured = true;

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"textMode":"claude"}""")), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.TextMode.ShouldBe(TextMode.Claude);
        project.ForecastParameters.TextMode.ShouldBe(TextMode.Claude);
        world.ConceptScheduler.Requested.ShouldBe([project.Id]);

        // Saying it again changes nothing and starts nothing.
        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"textMode":"claude"}""")), Ct);
        world.ConceptScheduler.Requested.Count.ShouldBe(1);

        // Going back to words is always possible, with or without a key.
        world.Concepts.IsConfigured = false;
        (await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"textMode":"words"}""")), Ct)).IsSuccess.ShouldBeTrue();
        project.ForecastParameters.TextMode.ShouldBe(TextMode.Words);
    }

    [Theory]
    [InlineData("\"Claude\"")]
    [InlineData("\"other\"")]
    [InlineData("1")]
    [InlineData("null")]
    public async Task Patch_TextMode_OnlyTheTwoNamesExactly(string literal)
        => (await PatchErrorsAsync("textMode", literal)).ShouldBe(["invalid"]);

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

        // Outside: refused on the key itself.
        (await PatchErrorsAsync(key, Literal(belowMin, integer))).ShouldContain("out_of_range", $"{key} below {bounds.Min}");
        (await PatchErrorsAsync(key, Literal(aboveMax, integer))).ShouldContain("out_of_range", $"{key} above {bounds.Max}");

        // On the edge that belongs to the interval, and just inside the one that does not: not refused as out of range.
        (await PatchErrorsAsync(key, Literal(atMin, integer))).ShouldNotContain("out_of_range", $"{key} at {atMin}");
        (await PatchErrorsAsync(key, Literal(atMax, integer))).ShouldNotContain("out_of_range", $"{key} at {atMax}");

        // A key that no other key is compared with is simply accepted at both edges (the weights and the risk thresholds are related).
        var related = ForecastParameterRules.All
            .SelectMany(rule => new[] { rule.MustBeLessThan }.OfType<string>().Select(other => (rule.Key, other)))
            .SelectMany(pair => new[] { pair.Key, pair.other })
            .Concat(["alphaText", "alphaLabels", "alphaArea"])
            .ToHashSet();
        if (!related.Contains(key))
        {
            (await PatchIsAcceptedAsync(key, Literal(atMin, integer))).ShouldBeTrue($"{key} at {atMin} is valid");
            (await PatchIsAcceptedAsync(key, Literal(atMax, integer))).ShouldBeTrue($"{key} at {atMax} is valid");
        }
    }

    [Fact]
    public async Task Get_NoKeyMayBeNull()
    {
        var (world, project) = LedProject();
        var bounds = (await ReadAsync(world, project)).Bounds;

        foreach (var key in bounds.Keys)
        {
            (await PatchErrorsAsync(key, "null")).ShouldBe(["invalid"], $"{key} may not be null");
        }
    }

    [Fact]
    public async Task Get_Relations_AreTheCrossFieldRulesOfPatch()
    {
        var (world, project) = LedProject();
        var bounds = (await ReadAsync(world, project)).Bounds;

        bounds.Where(pair => pair.Value.MustBeLessThan is not null).Select(pair => (pair.Key, pair.Value.MustBeLessThan)).ShouldBe(
            [("riskMediumFrom", "riskHighFrom")]);

        // Equal values break a "less than"; the weights must add up to one.
        (await PatchErrorsAsync("riskMediumFrom", "0.6")).ShouldBe(["must_be_less_than_high"]);
        (await PatchErrorsAsync("alphaText", "0.5")).ShouldBe(["must_sum_to_one"]);
    }

    [Fact]
    public async Task Patch_WeightsChangedTogether_AreValidWhenTheyAddUpToOne()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"alphaText":0.5,"alphaLabels":0.3}""")), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        project.ForecastParameters.AlphaText.ShouldBe(0.5);
        project.ForecastParameters.AlphaLabels.ShouldBe(0.3);
    }

    [Fact]
    public async Task Patch_TheKeysOfTheEarlierEngine_AreUnknown()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"k":5,"tauDays":null,"omega":{"text":3},"kappa":2}""")), Ct);

        result.Error!.FieldErrors!.Keys.OrderBy(key => key, StringComparer.Ordinal).ShouldBe(["k", "kappa", "omega", "tauDays"]);
        result.Error.FieldErrors.Values.ShouldAllBe(codes => codes.SequenceEqual(new[] { "unknown" }));
    }

    // ---- nothing is written

    [Fact]
    public async Task Get_ChangesNothing_AndRecordsNothing()
    {
        var (world, project) = LedProject();
        var parameters = project.ForecastParameters;
        var versions = (project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt);
        world.Time.Advance(TimeSpan.FromHours(1));

        await ReadAsync(world, project);
        await ReadAsync(world, project);

        project.ForecastParameters.ShouldBe(parameters);
        (project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt).ShouldBe(versions);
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
