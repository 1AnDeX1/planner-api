namespace Planner.WebApi.Contracts;

/// <summary>Response of <c>GET /api/v1/system/ping</c>.</summary>
public sealed record PingResponse(string Status, DateTimeOffset Time);
