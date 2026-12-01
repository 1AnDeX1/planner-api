using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// The backlog of <c>DEMO</c> (plan 17): its generated open issues plus a few written by hand, some of them of a type the history does not
/// have (<see cref="UnknownType"/>, a forecast of it is refused with <c>noHistory</c>). The order comes from a PCG32 stream of its own, so
/// nothing of the generated dataset changes. Other projects have no backlog data, and so no sprints.
/// </summary>
internal static class BacklogGenerator
{
    public const string UnknownType = "Spike";

    private sealed record Extra(
        string Type, string Component, string[] Labels, string Summary, string Description, int? EstimateMinutes, bool InSprint, int DaysOld);

    private static readonly Extra[] Extras =
    [
        new(UnknownType, "auth", ["login", "security"], "Investigate passkey login for mobile sessions",
            "Compare the passkey flows and note what the session and the token need.", 240, true, 12),
        new(UnknownType, "search", ["search"], "Дослідити ранжування пошук для підказки",
            "Порівняти варіанти ранжування та релевантність підказок.", null, false, 9),
        new(UnknownType, "performance", ["performance", "slow"], "Evaluate cache latency options for reports",
            "Measure the throughput and the memory of the cache candidates.", 480, false, 21),
        new("Story", "export", ["export", "files"], "Support export csv for large archive",
            "The export of a large report has to stream the file.", 360, true, 6),
        new("Bug", "api", ["api", "backend"], "Fix api pagination crashes on endpoint filter",
            "The endpoint returns the same page twice when a filter is set.", null, false, 4),
    ];

    public static FakeBacklog Generate(string projectKey, IReadOnlyList<TrackerIssue> issues)
    {
        if (projectKey != FakeDatasetSpec.BacklogProjectKey)
        {
            return FakeBacklog.None;
        }

        var highest = issues.Count == 0 ? 0 : issues.Max(issue => KeyNumber(issue.Key));
        var extra = Extras.Select((item, index) => Build(projectKey, highest + index + 1, item)).ToList();

        var open = issues.Where(issue => !issue.IsDone).ToList();
        var sprint = open.Where(issue => FakeBacklog.StatusOf(issue) == FakeBacklog.InProgressStatus).Select(issue => issue.Key)
            .Concat(extra.Where((_, index) => Extras[index].InSprint).Select(issue => issue.Key))
            .ToList();
        var inSprint = sprint.ToHashSet(StringComparer.Ordinal);
        var rest = open.Concat(extra).Select(issue => issue.Key).Where(key => !inSprint.Contains(key)).ToList();

        // The sprint is on top of the backlog; inside each part the order is drawn.
        var random = new Pcg32(FakeDatasetSpec.Seed, FakeDatasetSpec.BacklogStream);
        random.Shuffle(sprint);
        random.Shuffle(rest);

        return new FakeBacklog(extra, [.. sprint, .. rest], FakeDatasetSpec.SprintName, inSprint);
    }

    internal static int KeyNumber(string key)
        => int.TryParse(key.AsSpan(key.LastIndexOf('-') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static TrackerIssue Build(string projectKey, int number, Extra item)
    {
        var created = FakeDatasetSpec.AnchorDate.AddDays(-item.DaysOld).AddHours(9);
        IReadOnlyList<string> components = [item.Component];
        IReadOnlyList<string> labels = [.. item.Labels];

        return new TrackerIssue(
            ExternalId: (10000 + number).ToString(CultureInfo.InvariantCulture),
            Key: $"{projectKey}-{number.ToString(CultureInfo.InvariantCulture)}",
            IssueType: item.Type,
            Priority: "Medium",
            ParentKey: null,
            Summary: item.Summary,
            DescriptionPlain: item.Description,
            Components: components,
            Labels: labels,
            CreatedAt: created,
            UpdatedAt: created.AddHours(1),
            IsDone: false,
            CompletedAt: null,
            CompletionBeforeCreated: false,
            Resolution: null,
            OriginalEstimateMinutes: item.EstimateMinutes,
            TimeSpentMinutes: null,
            StoryPoints: null,
            Snapshot: new CreationSnapshot(item.Type, components, labels, item.Summary, item.Description),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialAssigneeId: null,
            InitialStoryPoints: null,
            BotAccountIds: [FakeDatasetSpec.BotAccountId],
            Changes: []);
    }
}
