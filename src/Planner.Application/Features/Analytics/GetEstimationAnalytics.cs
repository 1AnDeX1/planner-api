using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// One group of the team analytics. A <c>Hidden</c> group has <b>every</b> other field <c>null</c>, the issue count and the person count
/// as well: that a group has two issues or two people is what must not be disclosed.
/// </summary>
public sealed record EstimationGroupDto(
    string Value,
    bool Hidden,
    bool? LowData,
    int? IssueCount,
    int? PersonCount,
    double? MedianActualToEstimate,
    double? WithinFactorShare);

public sealed record EstimationAnalyticsDto(
    string GroupBy,
    int MinPersons,
    decimal Factor,
    IReadOnlyList<EstimationGroupDto> Groups);

/// <param name="GroupBy"><c>type</c> or <c>component</c>.</param>
public sealed record GetEstimationAnalyticsQuery(Guid ProjectId, string? GroupBy) : IQuery<EstimationAnalyticsDto>;

public sealed class GetEstimationAnalyticsValidator : AbstractValidator<GetEstimationAnalyticsQuery>
{
    public GetEstimationAnalyticsValidator()
    {
        RuleFor(x => x.GroupBy)
            .Cascade(CascadeMode.Stop)
            .Must(value => !string.IsNullOrEmpty(value)).WithErrorCode("required")
            .Must(value => value is "type" or "component").WithErrorCode("invalid");
    }
}

/// <summary>
/// How well the team's estimates hold, by issue type or component, for a team lead. Nobody is named: a group is shown only when at least
/// <c>max(3, kMinGroup)</c> different people worked on its issues. The raw counts arrive from the query and stop here.
/// </summary>
public sealed class GetEstimationAnalyticsHandler(
    IProjectAccess access,
    IProjectQueries projects,
    IAccuracyQueries queries) : IQueryHandler<GetEstimationAnalyticsQuery, EstimationAnalyticsDto>
{
    public async Task<Result<EstimationAnalyticsDto>> HandleAsync(GetEstimationAnalyticsQuery query, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var minPersons = AnalyticsRules.GroupSize((await projects.GetForecastParametersAsync(query.ProjectId, ct)).KMinGroup);
        var grouping = query.GroupBy == "component" ? EstimationGrouping.Component : EstimationGrouping.Type;

        var rows = await queries.GetEstimationGroupsAsync(query.ProjectId, grouping, AnalyticsRules.Factor, ct);

        var shown = rows
            .Where(row => row.PersonCount >= minPersons)
            .OrderByDescending(row => row.IssueCount)
            .ThenBy(row => row.Value, StringComparer.Ordinal)
            .Select(row => new EstimationGroupDto(
                row.Value,
                false,
                row.IssueCount < AnalyticsRules.MinSamples,
                row.IssueCount,
                row.PersonCount,
                row.MedianActualToEstimate,
                (double)row.WithinFactorCount / row.IssueCount));

        var hidden = rows
            .Where(row => row.PersonCount < minPersons)
            .OrderBy(row => row.Value, StringComparer.Ordinal)
            .Select(row => new EstimationGroupDto(row.Value, true, null, null, null, null, null));

        return new EstimationAnalyticsDto(query.GroupBy!, minPersons, AnalyticsRules.Factor, [.. shown, .. hidden]);
    }
}
