using System.Text.Json;
using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>Short ways to build the inputs of the engine and to compare its outputs bit by bit.</summary>
internal static class ForecastBuilders
{
    public static readonly DateTimeOffset AsOf = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    public static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    public static ForecastRequest Request(
        string? type = "story",
        string[]? components = null,
        string[]? labels = null,
        int? complexity = 5,
        string[]? tokens = null,
        int? estimate = null,
        DateTimeOffset? asOf = null,
        IEnumerable<Guid>? excluded = null,
        IReadOnlyDictionary<Guid, WeightHint>? hints = null,
        IEnumerable<Guid>? forced = null)
        => new(
            type,
            Set(components ?? []),
            Set(labels ?? []),
            complexity,
            Set(tokens ?? []),
            estimate,
            asOf ?? AsOf,
            (excluded ?? []).ToHashSet(),
            hints ?? new Dictionary<Guid, WeightHint>(),
            (forced ?? []).ToHashSet());

    public static HistoricalIssue Issue(
        string key,
        string? type = "story",
        string[]? components = null,
        string[]? labels = null,
        int? complexity = 5,
        string[]? tokens = null,
        int daysBeforeAsOf = 10,
        int activeMinutes = 100,
        int? estimate = null,
        Guid? id = null)
        => new(
            id ?? Guid.NewGuid(),
            key,
            type,
            Set(labels ?? []),
            Set(components ?? []),
            complexity,
            Set(tokens ?? []),
            AsOf.AddDays(-daysBeforeAsOf),
            activeMinutes,
            estimate);

    public static HistorySnapshot Snapshot(IEnumerable<HistoricalIssue> issues)
        => new(Guid.Empty, 1, [.. issues]);

    /// <summary>
    /// A serialization that distinguishes two results exactly: <c>double</c> values are written with the shortest text that reads
    /// back to the same bits, so equal text means equal bits.
    /// </summary>
    public static string Fingerprint(ForecastResult result) => JsonSerializer.Serialize(result);
}
