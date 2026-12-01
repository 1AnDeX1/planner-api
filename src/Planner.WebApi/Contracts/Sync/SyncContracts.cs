namespace Planner.WebApi.Contracts.Sync;

/// <summary>Body of <c>POST /projects/{id}/sync</c>. <c>kind</c> is <c>full</c>, <c>incremental</c> or <c>recompute</c>.</summary>
public sealed record StartSyncRequest(string? Kind);

/// <summary>Body of <c>PUT /projects/{id}/sync-schedule</c>. <c>autoSyncMode</c> is <c>off</c>, <c>hourly</c>, <c>every6h</c> or <c>daily</c>.</summary>
public sealed record UpdateSyncScheduleRequest(string? AutoSyncMode);
