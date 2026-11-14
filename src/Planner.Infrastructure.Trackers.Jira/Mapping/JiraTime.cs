using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>
/// Moments as Jira writes them: ISO-8601 with an offset (<c>2026-03-01T10:15:30.000+0200</c>, the offset without a colon as Jira
/// does it, or with one, or <c>Z</c>) or epoch milliseconds (a number or a string of digits). The result is always UTC.
/// </summary>
internal static partial class JiraTime
{
    public static DateTimeOffset? Parse(JsonElement? value) => value is { } element ? Parse(element) : null;

    public static DateTimeOffset? Parse(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetInt64(out var millis):
                return FromEpochMilliseconds(millis);
            case JsonValueKind.String:
                return Parse(value.GetString());
            default:
                return null;
        }
    }

    public static DateTimeOffset? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();

        if (trimmed.Length is >= 10 and <= 15 && trimmed.All(char.IsAsciiDigit) && long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var millis))
        {
            return FromEpochMilliseconds(millis);
        }

        // "+0200" -> "+02:00"
        var normalized = OffsetWithoutColon().Replace(trimmed, "$1:$2");
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : null;
    }

    private static DateTimeOffset? FromEpochMilliseconds(long millis)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(millis);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OffsetWithoutColon();
}
