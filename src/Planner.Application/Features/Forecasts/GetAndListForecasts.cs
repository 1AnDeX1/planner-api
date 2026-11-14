using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Forecasts;

public sealed record GetForecastQuery(Guid ProjectId, Guid ForecastId) : IQuery<ForecastDto>;

/// <summary>A forecast, for its author only. Somebody else's forecast (a team lead's included) is "not found".</summary>
public sealed class GetForecastHandler(
    IProjectAccess access,
    IPredictionRepository predictions,
    ForecastDtoMapper mapper) : IQueryHandler<GetForecastQuery, ForecastDto>
{
    public async Task<Result<ForecastDto>> HandleAsync(GetForecastQuery query, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var prediction = await predictions.GetOwnedAsync(query.ProjectId, query.ForecastId, member.Value.UserId, track: false, ct);
        return prediction is null
            ? Error.NotFound(ForecastErrors.NotFoundCode)
            : await mapper.MapAsync(prediction, ct);
    }
}

public sealed record ListForecastsQuery(Guid ProjectId, int Page, int PageSize) : IQuery<PagedResult<ForecastListItemDto>>;

public sealed class ListForecastsValidator : AbstractValidator<ListForecastsQuery>
{
    public const int MaxPageSize = 100;

    public ListForecastsValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithErrorCode("out_of_range");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize).WithErrorCode("out_of_range");
    }
}

/// <summary>The caller's own forecasts in the project, newest first. The user comes from the token, never from the request.</summary>
public sealed class ListForecastsHandler(
    IProjectAccess access,
    IPredictionQueries queries) : IQueryHandler<ListForecastsQuery, PagedResult<ForecastListItemDto>>
{
    public async Task<Result<PagedResult<ForecastListItemDto>>> HandleAsync(ListForecastsQuery query, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        return Result.Success(await queries.ListAsync(query.ProjectId, member.Value.UserId, query.Page, query.PageSize, ct));
    }
}
