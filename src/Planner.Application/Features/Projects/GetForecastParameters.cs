using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Meta;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

public sealed record GetForecastParametersQuery(Guid ProjectId) : IQuery<ForecastParametersSettingsDto>;

/// <summary>
/// The bounds a value of one numeric parameter must respect, from <see cref="ForecastParameterRules"/> (the rules <c>PATCH</c> validates with).
/// <c>minExclusive</c>/<c>maxExclusive</c> say whether the bound itself is refused. <c>mustBeLessThan</c> names another key the value is also
/// compared with (<c>riskMediumFrom</c> below <c>riskHighFrom</c>). The weights <c>alphaText</c>, <c>alphaLabels</c> and <c>alphaArea</c> must also add up to 1.
/// </summary>
public sealed record ParameterBoundsDto(
    double Min,
    double Max,
    bool MinExclusive,
    bool MaxExclusive,
    string? MustBeLessThan)
{
    public static ParameterBoundsDto From(ParameterRule rule)
        => new(rule.Min, rule.Max, rule.MinExclusive, rule.MaxExclusive, rule.MustBeLessThan);
}

/// <summary>
/// How much of the history has its concepts extracted (read only). Without <c>claude</c> the counts are still shown: the index may be built
/// before the mode is switched on.
/// </summary>
/// <param name="Mode">The text mode the project asks for.</param>
/// <param name="Extracted">The usable issues whose concepts of the current version are stored.</param>
/// <param name="Eligible">The usable issues of the project.</param>
public sealed record TextIndexDto(string Mode, int Extracted, int Eligible);

/// <summary>
/// Everything a settings screen needs about the forecast parameters of a project. Every map is keyed by the same flat keys of the numeric
/// parameters (the keys of validation errors and of the audit log); <c>textMode</c> is separate because it is not a number.
/// </summary>
/// <param name="Engine">The forecast engine in use.</param>
/// <param name="Parameters">The current values of the project.</param>
/// <param name="Defaults">The values a new project starts with.</param>
/// <param name="Bounds">Per key: the bounds the values must respect.</param>
/// <param name="TextMode">The way the text is compared (<c>words</c> or <c>claude</c>).</param>
/// <param name="DefaultTextMode">The mode a new project starts with.</param>
/// <param name="AvailableTextModes">The modes that can be switched on now (<c>claude</c> needs a key on the server).</param>
public sealed record ForecastParametersSettingsDto(
    string Engine,
    IReadOnlyDictionary<string, double?> Parameters,
    IReadOnlyDictionary<string, double?> Defaults,
    IReadOnlyDictionary<string, ParameterBoundsDto> Bounds,
    string TextMode,
    string DefaultTextMode,
    IReadOnlyList<string> AvailableTextModes,
    TextIndexDto TextIndex);

/// <summary>
/// Reads the forecast parameters of a project with their defaults and bounds. Team leads only, like the update. Writes nothing and
/// records nothing in the audit log.
/// </summary>
public sealed class GetForecastParametersHandler : IQueryHandler<GetForecastParametersQuery, ForecastParametersSettingsDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _queries;
    private readonly IOptions<ForecastingOptions> _forecasting;
    private readonly ITextConceptExtractor _concepts;
    private readonly IConceptIndexStore _index;

    public GetForecastParametersHandler(
        IProjectAccess access,
        IProjectQueries queries,
        IOptions<ForecastingOptions> forecasting,
        ITextConceptExtractor concepts,
        IConceptIndexStore index)
    {
        _access = access;
        _queries = queries;
        _forecasting = forecasting;
        _concepts = concepts;
        _index = index;
    }

    public async Task<Result<ForecastParametersSettingsDto>> HandleAsync(GetForecastParametersQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var current = await _queries.GetForecastParametersAsync(query.ProjectId, ct);
        var rules = ForecastParameterRules.All;
        var counts = await _index.CountAsync(query.ProjectId, _concepts.Version, ct);

        return new ForecastParametersSettingsDto(
            _forecasting.Value.Engine,
            Values(rules, current),
            Values(rules, ForecastParameters.Default),
            rules.ToDictionary(rule => rule.Key, ParameterBoundsDto.From, StringComparer.Ordinal),
            ForecastParameters.TextModeName(current.TextMode),
            ForecastParameters.TextModeName(ForecastParameters.Default.TextMode),
            _concepts.IsConfigured ? ["words", "claude"] : ["words"],
            new TextIndexDto(ForecastParameters.TextModeName(current.TextMode), counts.Extracted, counts.Eligible));
    }

    private static Dictionary<string, double?> Values(IReadOnlyList<ParameterRule> rules, ForecastParameters parameters)
        => rules.ToDictionary(rule => rule.Key, rule => rule.Get(parameters), StringComparer.Ordinal);
}
