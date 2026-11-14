namespace Planner.Domain.Common;

/// <summary>A validation failure of one field: <paramref name="Field"/> is camelCase, <paramref name="Code"/> a stable code (no text).</summary>
public sealed record Violation(string Field, string Code);
