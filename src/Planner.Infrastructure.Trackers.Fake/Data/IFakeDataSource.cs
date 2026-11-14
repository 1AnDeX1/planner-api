using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>A project of the demo tracker with its statuses and issues (history included).</summary>
public sealed record FakeProjectData(
    string ExternalId,
    string Key,
    string Name,
    IReadOnlyList<TrackerStatus> Statuses,
    IReadOnlyList<TrackerIssue> Issues);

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
