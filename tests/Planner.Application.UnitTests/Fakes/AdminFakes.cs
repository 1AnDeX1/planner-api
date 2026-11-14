using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Audit;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>
/// An audit log store that keeps whatever is put in it (private entries too) and applies the filter it is given, like the real query:
/// the white list is the caller's argument, so a test can see what the handler passes.
/// </summary>
internal sealed class FakeAuditQueries : IAuditQueries
{
    public List<(Guid ProjectId, string Action, DateTimeOffset At, Guid? UserId)> Stored { get; } = [];

    /// <summary>The white list of the last call.</summary>
    public IReadOnlyCollection<string>? LastActions { get; private set; }

    public int Calls { get; private set; }

    public Task<PagedResult<AuditEntryDto>> ListAsync(
        Guid projectId,
        IReadOnlyCollection<string> actions,
        string? action,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        Calls++;
        LastActions = actions;

        var all = Stored
            .Where(entry => entry.ProjectId == projectId && actions.Contains(entry.Action))
            .Where(entry => action is null || entry.Action == action)
            .Where(entry => from is null || entry.At >= from)
            .Where(entry => to is null || entry.At < to)
            .OrderByDescending(entry => entry.At)
            .Select((entry, index) => new AuditEntryDto(index + 1, entry.At, entry.Action, "project", null, null, null))
            .ToArray();

        return Task.FromResult(new PagedResult<AuditEntryDto>([.. all.Skip((page - 1) * pageSize).Take(pageSize)], page, pageSize, all.Length));
    }
}
