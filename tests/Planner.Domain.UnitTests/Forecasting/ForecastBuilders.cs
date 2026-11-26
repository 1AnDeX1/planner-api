using System.Text.Json;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>Short ways to build the inputs of the engine and to compare its outputs bit by bit.</summary>
internal static class ForecastBuilders
{
    public static readonly DateTimeOffset AsOf = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    public static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    public static ForecastRequest Request(
        string type = "story",
        string[]? components = null,
        string[]? labels = null,
        string[]? tokens = null,
        string[]? concepts = null,
        int? estimate = null,
        DateTimeOffset? asOf = null,
        IEnumerable<Guid>? excluded = null,
        IEnumerable<Guid>? forced = null)
        => new(
            type,
            Set(components ?? []),
            Set(labels ?? []),
            tokens ?? [],
            concepts,
            estimate,
            asOf ?? AsOf,
            (excluded ?? []).ToHashSet(),
            (forced ?? []).ToHashSet());

    public static HistoricalIssue Issue(
        string key,
        string? type = "story",
        string[]? components = null,
        string[]? labels = null,
        string[]? tokens = null,
        string[]? concepts = null,
        int daysBeforeAsOf = 10,
        int minutes = 100,
        int? estimate = null,
        Guid? id = null)
        => new(
            id ?? Guid.NewGuid(),
            key,
            type,
            Set(labels ?? []),
            Set(components ?? []),
            tokens ?? [],
            concepts,
            AsOf.AddDays(-daysBeforeAsOf),
            minutes,
            estimate);

    public static HistorySnapshot Snapshot(IEnumerable<HistoricalIssue> issues)
        => new(Guid.Empty, 1, [.. issues]);

    public static ClusterModel Model(
        IEnumerable<HistoricalIssue> issues,
        ForecastParameters? parameters = null,
        DateTimeOffset? asOf = null,
        TextMode mode = TextMode.Words)
        => ClusterModelBuilder.Build(Snapshot(issues), parameters ?? ForecastParameters.Default, asOf ?? AsOf, mode);

    /// <summary>Runs the whole path: the model at the moment of the forecast and the engine.</summary>
    public static ForecastResult Run(
        ForecastRequest request,
        IEnumerable<HistoricalIssue> issues,
        ForecastParameters? parameters = null,
        TextMode mode = TextMode.Words)
    {
        var effective = parameters ?? ForecastParameters.Default;
        return new ClusterForecastEngine().Run(request, Model(issues, effective, request.AsOf, mode), effective);
    }

    /// <summary>
    /// A well-separated group: the issues of group <paramref name="group"/> use the words of that group only (three of its eight each), so
    /// that the groups do not overlap in the text, and all of them end at <paramref name="minutes"/> plus a small spread. With
    /// <paramref name="uniqueWord"/> every issue also has a word of its own, so that no two issues are equal.
    /// </summary>
    public static IEnumerable<HistoricalIssue> Group(
        int group,
        int count,
        int minutes,
        string type = "story",
        int firstNumber = 0,
        string[]? labels = null,
        string[]? components = null,
        bool uniqueWord = false)
    {
        for (var i = 0; i < count; i++)
        {
            var number = firstNumber + i;
            string[] tokens = [$"g{group}w{i % 8}", $"g{group}w{(i + 1) % 8}", $"g{group}w{(i + 3) % 8}", "common"];
            yield return Issue(
                $"G{group}-{number:0000}",
                type,
                components: components,
                labels: labels,
                tokens: uniqueWord ? [.. tokens, $"g{group}u{number}"] : tokens,
                daysBeforeAsOf: 1 + (i % 300),
                minutes: minutes + (i % 5));
        }
    }

    /// <summary>
    /// A serialization that distinguishes two results exactly: <c>double</c> values are written with the shortest text that reads
    /// back to the same bits, so equal text means equal bits.
    /// </summary>
    public static string Fingerprint(ForecastResult result) => JsonSerializer.Serialize(result);
}
