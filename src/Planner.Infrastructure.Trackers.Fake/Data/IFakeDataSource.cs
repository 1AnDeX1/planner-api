using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>A project of the demo tracker with its issues (the history of the fields Planner follows included).</summary>
public sealed record FakeProjectData(
    string ExternalId,
    string Key,
    string Name,
    IReadOnlyList<TrackerIssue> Issues)
{
    /// <summary>What the project has on its backlog beyond <see cref="Issues"/> (plan 17): further open issues, the order and the sprint.</summary>
    public FakeBacklog Backlog { get; init; } = FakeBacklog.None;

    /// <summary>Every issue of the project: the generated ones and the ones that exist only on the backlog.</summary>
    public IEnumerable<TrackerIssue> AllIssues => Issues.Concat(Backlog.ExtraIssues);
}

/// <summary>Where <see cref="FakeTrackerAdapter"/> gets its data. Tests give it small data sets of their own.</summary>
public interface IFakeDataSource
{
    IReadOnlyList<FakeProjectData> Projects { get; }
}

/// <summary>The generated demo dataset, created once on first use (thread-safe) and shared by every adapter.</summary>
public sealed class StandardFakeDataSource : IFakeDataSource
{
    private static readonly Lazy<FakeDataset> Shared = new(FakeDataset.Generate, LazyThreadSafetyMode.ExecutionAndPublication);

    public static StandardFakeDataSource Instance { get; } = new();

    /// <summary>The dataset with its truth.</summary>
    public static FakeDataset Dataset => Shared.Value;

    public IReadOnlyList<FakeProjectData> Projects => Dataset.Projects;
}
