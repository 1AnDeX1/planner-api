namespace Planner.WebApi.Contracts.Sync;

/// <summary>Body of <c>POST /projects/{id}/sync</c>. <c>kind</c> is <c>full</c>, <c>incremental</c> or <c>recompute</c>.</summary>
public sealed record StartSyncRequest(string? Kind);
