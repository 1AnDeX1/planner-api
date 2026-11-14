using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests.Support;

/// <summary>The shared standard dataset (generated once) and small helpers to read it.</summary>
internal static class DatasetAccess
{
    public const string DoneId = "6";
    public const string InTestingId = "7";

    public static FakeDataset Dataset => StandardFakeDataSource.Dataset;

    public static FakeProjectData Project(string key) => Dataset.Projects.Single(project => project.Key == key);

    public static FakeProjectTruth Truth(string key) => Dataset.Truth[key];

    public static IEnumerable<TrackerIssue> Completed(string key)
        => Project(key).Issues.Where(issue => issue.CurrentStatusCategory == TrackerCategory.Done);

    public static IEnumerable<TrackerIssue> Open(string key)
        => Project(key).Issues.Where(issue => issue.CurrentStatusCategory != TrackerCategory.Done);

    public static IEnumerable<(TrackerIssue Issue, FakeIssueTruth Truth)> Pairs(string key)
    {
        var truth = Truth(key);
        return Project(key).Issues.Select(issue => (issue, truth.ByKey(issue.Key)));
    }

    /// <summary>The moment of the last move to <c>Done</c>; <c>null</c> when the issue never was there.</summary>
    public static DateTimeOffset? CompletedAt(this TrackerIssue issue)
        => issue.Changes
            .Where(change => change.Field == TrackerFields.Status && change.ToId == DoneId)
            .Select(change => (DateTimeOffset?)change.At)
            .LastOrDefault();

    public static bool IsUkrainian(this TrackerIssue issue) => issue.Summary.Any(c => c is >= 'Ѐ' and <= 'ӿ');
}
