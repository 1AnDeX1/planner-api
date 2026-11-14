using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests.Support;

/// <summary>
/// A canonical text of one generated project (issues, then truth) and its SHA-256. The text does not depend on any serializer:
/// fixed field order, invariant culture, UTC instants, one record per line.
/// </summary>
internal static class DatasetFingerprint
{
    private const string Null = "<null>";

    public static string Of(FakeDataset dataset, string projectKey)
    {
        var project = dataset.Projects.Single(p => p.Key == projectKey);
        var text = Canonical(project, dataset.Truth[projectKey]);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static string Canonical(FakeProjectData project, FakeProjectTruth truth)
    {
        var text = new StringBuilder();
        text.Append("project|").Append(project.ExternalId).Append('|').Append(project.Key).Append('|').Append(project.Name).Append('\n');

        foreach (var status in project.Statuses)
        {
            text.Append("status|").Append(string.Join('|', status.ExternalId, status.Name, status.Category, Text(status.Position), status.InWorkflow)).Append('\n');
        }

        foreach (var issue in project.Issues)
        {
            Append(text, issue);
        }

        foreach (var row in truth.Issues)
        {
            text.Append("truth|").Append(string.Join('|', row.Key, row.Category, row.ActiveMinutes, row.Reopened, row.UsesHistoricalStatus, row.Theme, row.Complexity)).Append('\n');
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, TrackerIssue issue)
    {
        text.Append("issue|").Append(string.Join(
            '|',
            issue.ExternalId, issue.Key, issue.IssueType, Text(issue.Priority), Text(issue.ParentKey),
            issue.Summary, issue.DescriptionPlain,
            string.Join(';', issue.Components), string.Join(';', issue.Labels),
            Time(issue.CreatedAt), Time(issue.UpdatedAt), Text(issue.Resolution),
            Text(issue.OriginalEstimateMinutes), Text(issue.TimeSpentMinutes), Text(issue.StoryPoints),
            issue.CurrentStatus.ExternalId, issue.CurrentStatus.Name, issue.CurrentStatusCategory,
            issue.Snapshot.IssueType, string.Join(';', issue.Snapshot.Components), string.Join(';', issue.Snapshot.Labels), issue.Snapshot.Summary, issue.Snapshot.Description,
            issue.SnapshotQuality,
            issue.InitialStatus.ExternalId, issue.InitialStatus.Name, Text(issue.InitialAssigneeId), Text(issue.InitialStoryPoints),
            string.Join(';', issue.BotAccountIds.Order(StringComparer.Ordinal)))).Append('\n');

        foreach (var change in issue.Changes)
        {
            text.Append("change|").Append(string.Join(
                '|',
                Time(change.At), change.FieldId, change.Field, Text(change.FromId), Text(change.From), Text(change.ToId), Text(change.To), Text(change.AuthorId))).Append('\n');
        }
    }

    private static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static string Text(string? value) => value ?? Null;

    private static string Text(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? Null;

    private static string Text(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? Null;
}
