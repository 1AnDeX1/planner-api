using Planner.Application.Features.Issues;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>How an issue is shown in a forecast: the current key, name and address, and the type.</summary>
public sealed record IssueDisplay(string Key, string Title, string Url, string IssueType);

/// <summary>An imported issue as far as linking a forecast to it is concerned.</summary>
public sealed record IssueLinkTarget(Guid Id, bool IsEligible, bool DeletedInTracker, DateTimeOffset? CompletedAt, int? ActiveMinutes)
{
    /// <summary>
    /// Whether its active time is the fact of the forecasts linked to it: completed, usable, still in the tracker. The same rule the sync
    /// applies in SQL (<see cref="IPredictionFeedback"/>).
    /// </summary>
    public int? ActualMinutes => IsEligible && !DeletedInTracker && CompletedAt is not null ? ActiveMinutes : null;
}

public interface IIssueQueries
{
    /// <summary>The imported issue of the project with this key (upper case), in any state, or null.</summary>
    Task<IssueLinkTarget?> FindByKeyAsync(Guid projectId, string issueKey, CancellationToken ct);

    /// <summary>The display data of the issues of the project (any issue, whether usable or not); ids of other projects are not answered.</summary>
    Task<IReadOnlyDictionary<Guid, IssueDisplay>> GetDisplayAsync(Guid projectId, IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>
    /// Usable issues (eligible, not deleted in the tracker) whose key starts with <paramref name="q"/> or whose name contains it, the exact key
    /// first, then the key prefix, then the more similar names, then the newer. <paramref name="q"/> is text, not a pattern.
    /// </summary>
    Task<IReadOnlyList<IssueSearchItemDto>> SearchEligibleAsync(Guid projectId, string q, int limit, CancellationToken ct);

    /// <summary>The issue with its timeline, or null when it is not in the project or is not usable as an analog.</summary>
    Task<IssueDetailsDto?> GetDetailsAsync(Guid projectId, Guid issueId, CancellationToken ct);
}
