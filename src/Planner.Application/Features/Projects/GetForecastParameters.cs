using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Meta;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

public sealed record GetForecastParametersQuery(Guid ProjectId) : IQuery<ForecastParametersSettingsDto>;

/// <summary>
/// The bounds a value of one parameter must respect, from <see cref="ForecastParameterRules"/> (the rules <c>PATCH</c> validates with).
/// <c>minExclusive</c>/<c>maxExclusive</c> say whether the bound itself is refused. <c>mustBeLessThan</c> and <c>mustNotExceed</c> name another key
/// the value is also compared with (<c>trustMediumFrom</c> below <c>trustHighFrom</c>; <c>calibrationMin</c> within <c>calibrationWindow</c>; for
/// the latter <c>max</c> is the highest the window can be).
/// </summary>
public sealed record ParameterBoundsDto(
    double Min,
    double Max,
    bool MinExclusive,
    bool MaxExclusive,
    bool Nullable,
    string? MustBeLessThan,
    string? MustNotExceed)
{
    public static ParameterBoundsDto From(ParameterRule rule)
        => new(rule.Min, rule.Max, rule.MinExclusive, rule.MaxExclusive, rule.Nullable, rule.MustBeLessThan, rule.MustNotExceed);
}

/// <summary>
/// Everything a settings screen needs about the forecast parameters of a project. Every map is keyed by the same flat keys; the weights of
/// <c>omega</c> are <c>omega.type</c>, <c>omega.labels</c>, … (the keys of validation errors and of the audit log; <c>PATCH</c> takes them nested).
/// </summary>
/// <param name="Engine">The forecast engine in use.</param>
/// <param name="Parameters">The current values of the project; <c>tauDays</c> is <c>null</c> for "no decay".</param>
/// <param name="Defaults">The values a new project starts with.</param>
/// <param name="ActiveInCurrentEngine">Per key: whether the current engine reads it (the others are stored for a later engine).</param>
/// <param name="Bounds">Per key: the bounds the values must respect.</param>
public sealed record ForecastParametersSettingsDto(
    string Engine,
    IReadOnlyDictionary<string, double?> Parameters,
    IReadOnlyDictionary<string, double?> Defaults,
    IReadOnlyDictionary<string, bool> ActiveInCurrentEngine,
    IReadOnlyDictionary<string, ParameterBoundsDto> Bounds);

/// <summary>
/// Reads the forecast parameters of a project with their defaults and bounds. Team leads only, like the update. Writes nothing and
/// records nothing in the audit log.
/// </summary>
public sealed class GetForecastParametersHandler(
    IProjectAccess access,
    IProjectQueries queries,
    IOptions<ForecastingOptions> forecasting) : IQueryHandler<GetForecastParametersQuery, ForecastParametersSettingsDto>
{
    public async Task<Result<ForecastParametersSettingsDto>> HandleAsync(GetForecastParametersQuery query, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var current = await queries.GetForecastParametersAsync(query.ProjectId, ct);
        var rules = ForecastParameterRules.All;

        return new ForecastParametersSettingsDto(
            forecasting.Value.Engine,
            Values(rules, current),
            Values(rules, ForecastParameters.Default),
            rules.ToDictionary(rule => rule.Key, IsActiveInCurrentEngine, StringComparer.Ordinal),
            rules.ToDictionary(rule => rule.Key, ParameterBoundsDto.From, StringComparer.Ordinal));
    }

    private static Dictionary<string, double?> Values(IReadOnlyList<ParameterRule> rules, ForecastParameters parameters)
        => rules.ToDictionary(rule => rule.Key, rule => rule.Get(parameters), StringComparer.Ordinal);

    /// <summary>The list of <see cref="ForecastParameterFields.ActiveInCurrentEngine"/> names <c>omega</c> for its five weights.</summary>
    private static bool IsActiveInCurrentEngine(ParameterRule rule)
    {
        var name = rule.Key.StartsWith($"{ForecastParameterFields.OmegaKey}.", StringComparison.Ordinal) ? ForecastParameterFields.OmegaKey : rule.Key;
        return ForecastParameterFields.ActiveInCurrentEngine.Contains(name);
    }
}
