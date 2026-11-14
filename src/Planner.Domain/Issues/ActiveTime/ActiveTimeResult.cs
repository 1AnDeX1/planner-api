namespace Planner.Domain.Issues.ActiveTime;

/// <summary>
/// <paramref name="ActiveMinutes"/> is authoritative; <paramref name="MinutesPerInterval"/> are rounded one by one,
/// so their sum may differ from it by a few minutes.
/// </summary>
public sealed record ActiveTimeResult(int ActiveMinutes, int Episodes, bool Reopened, IReadOnlyList<int> MinutesPerInterval);
