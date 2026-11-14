namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>How many issues of which kind a demo project has (the "composition" of plan 05).</summary>
public sealed record FakeProjectSpec(
    string ExternalId,
    string Key,
    string Name,
    ulong Stream,
    int Eligible,
    int Reopened,
    int HistoricalStatus,
    IReadOnlyList<ExcludedResolutionSpec> Excluded,
    int BelowMinThreshold,
    int NoInWorkTime,
    int SnapshotInconsistent,
    int OpenInProgress,
    int OpenToDo)
{
    /// <summary>The issues that reach <c>Done</c>: <see cref="Eligible"/> already holds the reopened and the historical ones.</summary>
    public int Completed => Eligible + Excluded.Sum(e => e.Count) + BelowMinThreshold + NoInWorkTime + SnapshotInconsistent;

    public int Open => OpenInProgress + OpenToDo;
}

public sealed record ExcludedResolutionSpec(string Resolution, int Count);

/// <summary>The fixed parameters of the demo dataset. Changing any of them changes the data (and its fingerprint in the tests).</summary>
public static class FakeDatasetSpec
{
    /// <summary>The "now" of the dataset: all completions are before it. Fixed, so that the data does not drift with the calendar.</summary>
    public static DateTimeOffset AnchorDate { get; } = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Completions fall into the 18 months before <see cref="AnchorDate"/>.</summary>
    public const int WindowMonths = 18;

    public static DateTimeOffset WindowStart { get; } = AnchorDate.AddMonths(-WindowMonths);

    public const ulong Seed = 42;

    /// <summary>The automation account: authors some transitions, is never an assignee, is listed as a bot on every issue.</summary>
    public const string BotAccountId = "bot-automation";

    /// <summary>The people of the demo tracker, by opaque account id (the model carries no names or emails).</summary>
    public static IReadOnlyList<string> AccountIds { get; } = ["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"];

    public static IReadOnlyList<FakeProjectSpec> Projects { get; } =
    [
        new("10001", "DEMO", "Demo Shop", Stream: 54,
            Eligible: 640, Reopened: 20, HistoricalStatus: 25,
            Excluded: [new("Won't Fix", 10), new("Duplicate", 7), new("Cannot Reproduce", 7)],
            BelowMinThreshold: 20, NoInWorkTime: 12, SnapshotInconsistent: 4,
            OpenInProgress: 10, OpenToDo: 5),
        new("10002", "SMALL", "Small Project", Stream: 55,
            Eligible: 12, Reopened: 0, HistoricalStatus: 0,
            Excluded: [new("Won't Fix", 1)],
            BelowMinThreshold: 1, NoInWorkTime: 1, SnapshotInconsistent: 0,
            OpenInProgress: 2, OpenToDo: 1),
    ];
}
