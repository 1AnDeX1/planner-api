using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

public enum SyncRequester
{
    User,
    Schedule,
}

/// <summary>A run as the API shows it. The error is reduced to its code: texts are the client's business.</summary>
public sealed record SyncRunDto(
    Guid Id,
    SyncKind Kind,
    SyncStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    int FetchedCount,
    int UpsertedCount,
    int EligibleCount,
    int IneligibleCount,
    string? ErrorCode,
    SyncRequester RequestedBy);

public sealed record StartSyncResult(Guid SyncRunId);

/// <summary>The API spelling of <see cref="SyncKind"/> in a request.</summary>
public static class SyncKinds
{
    public static bool TryParse(string? text, out SyncKind kind)
    {
        (var known, kind) = text switch
        {
            "full" => (true, SyncKind.Full),
            "incremental" => (true, SyncKind.Incremental),
            "recompute" => (true, SyncKind.Recompute),
            _ => (false, default(SyncKind)),
        };
        return known;
    }
}

internal static class SyncErrors
{
    public const string AlreadyRunningCode = "sync.already_running";
    public const string UnexpectedCode = "sync.unexpected";
    public const string StaleCode = "stale";
}
