using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Forecasts;

/// <summary>An issue type of the usable history. <c>Forecastable</c>: it has at least <c>nMin</c> usable issues, so a forecast for it can be made.</summary>
public sealed record ForecastInputTypeDto(string Name, int EligibleCount, bool Forecastable);

/// <summary>A component or a label of the usable history and the number of usable issues that have it.</summary>
public sealed record ForecastInputValueDto(string Name, int Count);

/// <summary>The values of the fields of the forecast form.</summary>
public sealed record ForecastInputOptionsDto(
    IReadOnlyList<ForecastInputTypeDto> Types,
    IReadOnlyList<ForecastInputValueDto> Components,
    IReadOnlyList<ForecastInputValueDto> Labels);

public sealed record GetForecastInputOptionsQuery(Guid ProjectId) : IQuery<ForecastInputOptionsDto>;

/// <summary>
/// What the forecast form offers: every issue type of the usable history (with whether the type has enough issues, <c>nMin</c> of the project),
/// and the most frequent components and labels (at most <see cref="MaxValues"/> each), most frequent first, then by name (ordinal). Counted over the
/// usable issues that are not deleted in the tracker, from the snapshot of the features. For any member of the project.
/// </summary>
public sealed class GetForecastInputOptionsHandler : IQueryHandler<GetForecastInputOptionsQuery, ForecastInputOptionsDto>
{
    public const int MaxValues = 100;

    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IFacetsQueries _facets;

    public GetForecastInputOptionsHandler(IProjectAccess access, IProjectQueries projects, IFacetsQueries facets)
    {
        _access = access;
        _projects = projects;
        _facets = facets;
    }

    public async Task<Result<ForecastInputOptionsDto>> HandleAsync(GetForecastInputOptionsQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var nMin = (await _projects.GetForecastParametersAsync(query.ProjectId, ct)).NMin;
        var facets = await _facets.GetAsync(query.ProjectId, MaxValues, ct);

        return new ForecastInputOptionsDto(
            [.. facets.IssueTypes.Select(type => new ForecastInputTypeDto(type.Value, type.Count, type.Count >= nMin))],
            [.. facets.Components.Take(MaxValues).Select(value => new ForecastInputValueDto(value.Value, value.Count))],
            [.. facets.Labels.Take(MaxValues).Select(value => new ForecastInputValueDto(value.Value, value.Count))]);
    }
}
