using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record ConnectionProjectDto(string ExternalId, string Key, string Name, bool AlreadyLinked);

public sealed record ListConnectionProjectsQuery(Guid ConnectionId, string? Q) : IQuery<IReadOnlyList<ConnectionProjectDto>>;

public sealed class ListConnectionProjectsValidator : AbstractValidator<ListConnectionProjectsQuery>
{
    public const int MaxFilterLength = 100;

    public ListConnectionProjectsValidator()
        => RuleFor(x => x.Q).MaximumLength(MaxFilterLength).WithErrorCode("too_long");
}

public sealed class ListConnectionProjectsHandler(
    ICurrentUser currentUser,
    ITrackerConnectionRepository connections,
    IConnectionQueries queries,
    ITrackerAdapterFactory adapters,
    IConnectionInfoFactory infos) : IQueryHandler<ListConnectionProjectsQuery, IReadOnlyList<ConnectionProjectDto>>
{
    public const int MaxItems = 200;

    public async Task<Result<IReadOnlyList<ConnectionProjectDto>>> HandleAsync(ListConnectionProjectsQuery query, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(currentUser, connections, query.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        var adapter = adapters.Get(connection.Type);
        if (adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        var info = infos.Create(connection);
        if (info.IsFailure)
        {
            return info.Error!;
        }

        var listed = await adapter.ListProjectsAsync(info.Value, ct);
        if (listed.IsFailure)
        {
            return listed.Error!;
        }

        var filter = query.Q?.Trim();
        var linked = await queries.ListLinkedProjectsAsync(connection.Id, ct);
        var linkedIds = linked.Select(project => project.ExternalId).ToHashSet(StringComparer.Ordinal);
        var linkedKeys = linked.Select(project => project.ExternalKey).ToHashSet(StringComparer.Ordinal);

        IReadOnlyList<ConnectionProjectDto> items = listed.Value
            .Where(project => string.IsNullOrEmpty(filter)
                              || project.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)
                              || project.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(MaxItems)
            .Select(project => new ConnectionProjectDto(
                project.ExternalId,
                project.Key,
                project.Name,
                linkedIds.Contains(project.ExternalId) || linkedKeys.Contains(project.Key)))
            .ToArray();

        return Result.Success(items);
    }
}
