namespace Planner.WebApi.Contracts.Backlog;

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts/from-backlog</c>: the key of an open issue of the tracker, for example <c>DEMO-716</c> (the
/// case does not matter). <c>confidentInTask</c> as in <c>createForecast</c>, false by default. Nothing else about the issue is taken from you:
/// it is read from the tracker.
/// </summary>
public sealed record BacklogForecastRequest(string? ExternalKey, bool? ConfidentInTask = null);

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts/from-backlog/batch</c>: at most 30 keys; <c>confidentInTask</c> is one value for all of them.
/// </summary>
public sealed record BacklogBatchRequest(IReadOnlyList<string?>? ExternalKeys, bool? ConfidentInTask = null);
