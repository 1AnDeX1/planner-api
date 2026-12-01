using System.Globalization;
using System.Text;

namespace Planner.JiraSeed;

/// <summary>
/// The plan as a CSV file for the importers of Jira Cloud. Dates are written in UTC as <c>yyyy-MM-dd HH:mm:ss</c>; the same pattern has to be
/// chosen in the importer. A field with several values is a column repeated. A worklog cell is <c>comment;started;author;time</c>, or only the
/// time when no author is given. What the importers really accept is not verified (<c>docs/jira-smoke.md</c>).
/// </summary>
internal static class CsvExport
{
    public const string DatePattern = "yyyy-MM-dd HH:mm:ss";
    private const string WorklogComment = "Planner seed";

    public static string Write(SeedPlan plan, string? worklogAuthor, bool worklogInMinutes)
    {
        if (worklogAuthor is not null && (worklogAuthor.Contains(';', StringComparison.Ordinal) || worklogAuthor.Contains('@', StringComparison.Ordinal)))
        {
            // An e-mail address is not written into files.
            throw new SeedException("--worklog-author: потрібен accountId, не адреса пошти.");
        }

        var components = plan.Issues.Max(issue => issue.Components.Count);
        var labels = plan.Issues.Max(issue => issue.Labels.Count);

        var csv = new StringBuilder();
        Row(csv,
        [
            "Summary", "Issue Type", "Status", "Resolution", "Created", "Resolved", "Description",
            .. Enumerable.Repeat("Component", components),
            .. Enumerable.Repeat("Labels", labels),
            "Original Estimate", "Worklog",
        ]);

        foreach (var issue in plan.Issues)
        {
            Row(csv,
            [
                issue.Summary,
                issue.IssueType,
                "Done",
                issue.Resolution,
                Date(issue.CreatedAt),
                Date(issue.CompletedAt),
                issue.Description,
                .. Pad(issue.Components, components),
                .. Pad(issue.Labels, labels),
                issue.OriginalEstimateMinutes is { } estimate ? Number(estimate * 60) : string.Empty,
                Worklog(issue, worklogAuthor, worklogInMinutes),
            ]);
        }

        return csv.ToString();
    }

    private static string Worklog(SeedIssue issue, string? author, bool inMinutes)
    {
        if (issue.TimeSpentMinutes is not { } minutes)
        {
            return string.Empty;
        }

        var time = Number(inMinutes ? minutes : minutes * 60);
        return author is null ? time : $"{WorklogComment};{Date(issue.WorkStartedAt!.Value)};{author};{time}";
    }

    private static IEnumerable<string> Pad(IReadOnlyList<string> values, int length)
        => values.Concat(Enumerable.Repeat(string.Empty, length - values.Count));

    private static string Date(DateTimeOffset value) => value.ToUniversalTime().ToString(DatePattern, CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Row(StringBuilder csv, IReadOnlyList<string> cells)
        => csv.AppendJoin(',', cells.Select(Cell)).Append("\r\n");

    private static string Cell(string value)
        => value.AsSpan().IndexOfAny(",\"\r\n;") >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
}
