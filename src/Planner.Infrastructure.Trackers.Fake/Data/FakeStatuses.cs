using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>The workflow of the demo projects (ids and names are part of the dataset; docs/fake-dataset.md).</summary>
internal static class FakeStatuses
{
    public static TrackerStatusRef ToDo { get; } = new("1", "To Do");

    public static TrackerStatusRef InProgress { get; } = new("2", "In Progress");

    public static TrackerStatusRef CodeReview { get; } = new("3", "Code Review");

    public static TrackerStatusRef Qa { get; } = new("4", "QA");

    public static TrackerStatusRef Blocked { get; } = new("5", "Blocked");

    public static TrackerStatusRef Done { get; } = new("6", "Done");

    /// <summary>
    /// A historical status: some issues pass through it, but the project's workflow does not list it any more, so
    /// <c>ListStatusesAsync</c> does not return it and it has no category there.
    /// </summary>
    public static TrackerStatusRef InTesting { get; } = new("7", "In Testing");

    /// <summary>What <c>ListStatusesAsync</c> returns for every demo project; positions follow the order.</summary>
    public static IReadOnlyList<TrackerStatus> Listed { get; } =
    [
        new(ToDo.ExternalId, ToDo.Name, TrackerCategory.ToDo, 1, true),
        new(InProgress.ExternalId, InProgress.Name, TrackerCategory.InProgress, 2, true),
        new(CodeReview.ExternalId, CodeReview.Name, TrackerCategory.InProgress, 3, true),
        new(Qa.ExternalId, Qa.Name, TrackerCategory.InProgress, 4, true),
        new(Blocked.ExternalId, Blocked.Name, TrackerCategory.InProgress, 5, true),
        new(Done.ExternalId, Done.Name, TrackerCategory.Done, 6, true),
    ];

    public static TrackerCategory CategoryOf(TrackerStatusRef status)
        => status.ExternalId == Done.ExternalId ? TrackerCategory.Done
            : status.ExternalId == ToDo.ExternalId ? TrackerCategory.ToDo
            : TrackerCategory.InProgress;
}
