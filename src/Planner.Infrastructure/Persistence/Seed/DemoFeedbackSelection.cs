using System.Text;

namespace Planner.Infrastructure.Persistence.Seed;

/// <summary>An imported issue of the demo project as far as the feedback seed is concerned: what to forecast, and when it was made and finished.</summary>
public sealed record DemoCandidate(
    Guid Id,
    string Key,
    string Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? Complexity,
    int? EstimateMinutes,
    DateTimeOffset CreatedAt,
    DateTimeOffset CompletedAt,
    Guid? PrimaryPersonId);

/// <summary>One place of the plan: a month and an author (by index). Named in the messages of failures, instead of any name or address.</summary>
public readonly record struct DemoCell(DemoMonth Month, int Author)
{
    public override string ToString() => $"month {Month}, author {Author + 1}";
}

/// <summary>
/// Which issues the feedback seed forecasts, and the small decisions that must not depend on chance: all by a hash of the issue key (FNV-1a),
/// so that the same data gives the same choice on every run and every machine.
/// </summary>
public static class DemoFeedbackSelection
{
    /// <summary>Changing it changes every choice below (a new generation of demo data).</summary>
    public const string Salt = "demo-feedback-v1";

    public const int NoEstimateEvery = 4;

    /// <summary>The 32-bit FNV-1a hash of the UTF-8 bytes of <paramref name="text"/>.</summary>
    public static uint Fnv1a(string text)
    {
        var hash = 2166136261u;
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            hash ^= value;
            hash = unchecked(hash * 16777619u);
        }

        return hash;
    }

    /// <summary>The order the candidates are tried in: the ones the preferred person did first, then the rest; inside each, by hash of the key (then the key).</summary>
    public static IReadOnlyList<DemoCandidate> Order(IEnumerable<DemoCandidate> candidates, Guid? preferredPersonId)
        => [.. candidates
            .OrderBy(candidate => preferredPersonId is { } person && candidate.PrimaryPersonId == person ? 0 : 1)
            .ThenBy(candidate => Fnv1a(candidate.Key + Salt))
            .ThenBy(candidate => candidate.Key, StringComparer.Ordinal)];

    /// <summary>The estimate the forecast of this issue is given: the one on the issue, except for about every fourth issue, which has none (so that there are forecasts without a risk too).</summary>
    public static int? EstimateFor(DemoCandidate candidate)
        => candidate.EstimateMinutes is > 0 and <= 600_000 && Fnv1a(candidate.Key + Salt + ":estimate") % NoEstimateEvery != NoEstimateEvery - 1
            ? candidate.EstimateMinutes
            : null;

    /// <summary>How long after the issue was completed the forecast is linked to it: 1 to 72 hours.</summary>
    public static TimeSpan LinkDelay(DemoCandidate candidate)
        => TimeSpan.FromHours(1 + (Fnv1a(candidate.Key + Salt + ":link") % 72));
}

/// <summary>
/// The issues still free to be forecast. Each is given out once for the whole seed, in the order of <see cref="DemoFeedbackSelection.Order"/>;
/// a place of the plan that cannot be filled is a failure that names it.
/// </summary>
public sealed class DemoCandidatePool
{
    private readonly Dictionary<DemoMonth, List<DemoCandidate>> _byMonth;
    private readonly HashSet<string> _used;

    /// <param name="usedKeys">Keys of issues earlier runs have forecast already; they are not given out again.</param>
    public DemoCandidatePool(IEnumerable<DemoCandidate> candidates, IEnumerable<string>? usedKeys = null)
    {
        _used = new HashSet<string>(usedKeys ?? [], StringComparer.Ordinal);
        _byMonth = candidates
            .GroupBy(candidate => DemoMonth.Of(candidate.CreatedAt))
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    /// <summary>The next issue created in the month of <paramref name="cell"/>, the preferred person's first; it is marked used.</summary>
    public DemoCandidate Next(DemoCell cell, Guid? preferredPersonId)
    {
        if (_byMonth.TryGetValue(cell.Month, out var inMonth))
        {
            var free = DemoFeedbackSelection.Order(inMonth.Where(candidate => !_used.Contains(candidate.Key)), preferredPersonId);
            if (free.Count > 0)
            {
                _used.Add(free[0].Key);
                return free[0];
            }
        }

        throw new InvalidOperationException($"The demo project has no more usable issues created in {cell.Month} to forecast for {cell}.");
    }
}
