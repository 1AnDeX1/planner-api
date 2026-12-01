namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// How many issues of which kind a demo project has (the "composition" of plan 05, redrawn by plan 13). The target time of an issue
/// is its logged time, else its estimate: so the eligible issues are split by what they carry (a worklog with or without an estimate,
/// or an estimate only), and some completed issues carry neither.
/// </summary>
public sealed record FakeProjectSpec(
    string ExternalId,
    string Key,
    string Name,
    ulong Stream,
    int WorklogWithEstimate,
    int WorklogOnly,
    int EstimateOnly,
    IReadOnlyList<ExcludedResolutionSpec> Excluded,
    int BelowMinThreshold,
    int BelowMinEstimateOnly,
    int NoTarget,
    int SnapshotInconsistent,
    int OpenInProgress,
    int OpenToDo)
{
    /// <summary>The issues that can serve as analogs.</summary>
    public int Eligible => WorklogWithEstimate + WorklogOnly + EstimateOnly;

    /// <summary>The issues that are done: the eligible ones and every kind of ineligible one.</summary>
    public int Completed => Eligible + Excluded.Sum(e => e.Count) + BelowMinThreshold + NoTarget + SnapshotInconsistent;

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

    /// <summary>The project that has a backlog with a running sprint (plan 17), the name of the sprint and the stream of its order.</summary>
    public const string BacklogProjectKey = "DEMO";

    public const string SprintName = "Demo Sprint 12";

    public const ulong BacklogStream = 56;

    /// <summary>The automation account: authors some transitions, is never an assignee, is listed as a bot on every issue.</summary>
    public const string BotAccountId = "bot-automation";

    /// <summary>The people of the demo tracker, by opaque account id (the model carries no names or emails).</summary>
    public static IReadOnlyList<string> AccountIds { get; } = ["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"];

    public static IReadOnlyList<FakeProjectSpec> Projects { get; } =
    [
        new("10001", "DEMO", "Demo Shop", Stream: 54,
            WorklogWithEstimate: 280, WorklogOnly: 120, EstimateOnly: 240,
            Excluded: [new("Won't Fix", 10), new("Duplicate", 7), new("Cannot Reproduce", 7)],
            BelowMinThreshold: 20, BelowMinEstimateOnly: 4, NoTarget: 12, SnapshotInconsistent: 4,
            OpenInProgress: 10, OpenToDo: 5),
        new("10002", "SMALL", "Small Project", Stream: 55,
            WorklogWithEstimate: 5, WorklogOnly: 3, EstimateOnly: 4,
            Excluded: [new("Won't Fix", 1)],
            BelowMinThreshold: 1, BelowMinEstimateOnly: 0, NoTarget: 1, SnapshotInconsistent: 0,
            OpenInProgress: 2, OpenToDo: 1),
    ];
}
