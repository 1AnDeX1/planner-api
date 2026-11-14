using System.Globalization;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>The one JQL query the adapter sends (plan 08, 8.4).</summary>
internal static class JiraJql
{
    private static readonly TimeSpan Truncation = TimeSpan.FromMinutes(1);

    // The offsets of time zones range from -12:00 to +14:00; a query written in UTC but read in a zone far to the west would start up to
    // 12 hours too late, so without a known zone the start is moved back by that much (more issues than needed is harmless, fewer is not).
    private static readonly TimeSpan UnknownZoneMargin = TimeSpan.FromHours(12);

    /// <summary>
    /// The completed issues of one project (an unbounded query is refused by Jira), oldest update first, ties by key. <c>updatedSince</c> is written in
    /// the time zone of the user (<b>verify</b>: that is how Jira reads a date in JQL), to the minute (Jira's precision) and <b>one minute earlier</b>
    /// than asked for, because the minute is cut off; the adapter filters the surplus out afterwards.
    /// </summary>
    public static string CompletedIssues(string projectKey, DateTimeOffset? updatedSince, string? userTimeZoneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectKey);

        var query = $"project = \"{Escape(projectKey)}\" AND statusCategory = Done";
        if (updatedSince is { } since)
        {
            query += $" AND updated >= \"{Format(since, userTimeZoneId)}\"";
        }

        return query + " ORDER BY updated ASC, key ASC";
    }

    /// <summary>A text for a JQL string literal: the backslash and the quote are escaped.</summary>
    public static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    internal static string Format(DateTimeOffset since, string? userTimeZoneId)
    {
        var instant = since.ToUniversalTime() - Truncation;
        DateTime local;

        if (FindZone(userTimeZoneId) is { } zone)
        {
            local = TimeZoneInfo.ConvertTime(instant, zone).DateTime;
        }
        else
        {
            local = (instant - UnknownZoneMargin).UtcDateTime;
        }

        var minute = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified);
        return minute.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static TimeZoneInfo? FindZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }
}
