using System.Globalization;
using System.Text;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>The JQL queries of the adapter: the completed issues (plan 08, 8.4) and the open ones (plan 17).</summary>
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

    /// <summary>
    /// The open issues of one project (plan 17), in the order of the backlog. There is no way to pass JQL in: <paramref name="text"/> only ever
    /// becomes words inside a <c>summary ~</c> literal. A site without the Rank field (no Jira Software) is ordered by creation.
    /// <para><c>openSprints()</c> and <c>ORDER BY Rank</c> behaved so on a company-managed project (live, 2026-11-29). TODO(verify): team-managed ones.</para>
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> is not blank and holds no word (<see cref="SearchWords"/>): the caller answers with nothing, since a filter must
    /// never be dropped silently.
    /// </exception>
    public static string OpenIssues(string projectKey, bool activeSprintOnly, string? text, bool hasRank)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectKey);

        var query = $"project = \"{Escape(projectKey)}\" AND statusCategory != Done";
        if (activeSprintOnly)
        {
            query += " AND sprint in openSprints()";
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var words = SearchWords(text);
            if (words.Length == 0)
            {
                throw new ArgumentException("The text holds nothing to search for.", nameof(text));
            }

            query += $" AND summary ~ \"{Escape(words)}\"";
        }

        return query + (hasRank ? " ORDER BY Rank ASC" : " ORDER BY created ASC, key ASC");
    }

    /// <summary>
    /// The words of a text a user typed: letters, digits, marks and apostrophes, in lower case, one space apart. Everything else separates
    /// words, so no quote, backslash or operator of the text search (<c>+ - &amp; | ! ( ) { } [ ] ^ ~ * ? :</c>) reaches Jira, and the lower case
    /// keeps <c>AND</c>, <c>OR</c> and <c>NOT</c> ordinary words. Empty when there is no letter or digit.
    /// <para>A live site (2026-11-29) matched all the words, by their stems and not by parts of words, Cyrillic and apostrophes included.</para>
    /// </summary>
    public static string SearchWords(string? text)
    {
        var cleaned = new StringBuilder();
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var keep = Rune.IsLetterOrDigit(rune)
                       || category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                       || rune.Value is '\'' or '’' or 'ʼ';
            cleaned.Append(keep ? Rune.ToLowerInvariant(rune).ToString() : " ");
        }

        // A word of apostrophes only is no word.
        return string.Join(' ', cleaned.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.EnumerateRunes().Any(Rune.IsLetterOrDigit)));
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
