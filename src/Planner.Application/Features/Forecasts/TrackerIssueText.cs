using System.Globalization;
using System.Text;

namespace Planner.Application.Features.Forecasts;

/// <summary>The texts of a forecast as they go to the tracker (plan 15). Pure functions.</summary>
public static class TrackerIssueText
{
    // TODO(verify): the limit of a summary in the tracker (255 is assumed from what users report, not from the documentation of the API),
    // docs/open-questions.md No 30, checklist in docs/jira-smoke.md.
    public const int MaxSummaryLength = 255;

    public const int MaxDescriptionLength = 32_000;

    /// <summary>
    /// One line: every line break (and any other control character) becomes one space, the ends are trimmed. Nothing is cut: a summary
    /// that is still too long is refused by the caller.
    /// </summary>
    public static string NormalizeSummary(string summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var line = new StringBuilder(summary.Length);
        for (var i = 0; i < summary.Length; i++)
        {
            var c = summary[i];
            if (c == '\r' && i + 1 < summary.Length && summary[i + 1] == '\n')
            {
                continue;
            }

            // U+2028 and U+2029 are line and paragraph separators, not control characters.
            line.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c);
        }

        return line.ToString().Trim();
    }

    /// <summary>
    /// The one line about the range of the forecast, in the language of the users of Planner (Ukrainian): it is written into the tracker, so
    /// the front end cannot translate it. Written only when the user asks for it; it becomes part of the text of the issue.
    /// </summary>
    public static string RangeLine(int p15Minutes, int p50Minutes, int p85Minutes)
        => $"Прогноз Planner: {Duration(p15Minutes)} – {Duration(p85Minutes)} (P15–P85), медіана {Duration(p50Minutes)}.";

    /// <summary>The description with the line about the range as a paragraph of its own at the end.</summary>
    public static string AppendParagraph(string? description, string paragraph)
        => string.IsNullOrWhiteSpace(description) ? paragraph : $"{description.TrimEnd()}\n\n{paragraph}";

    // Hours and minutes only: a "day" differs between teams.
    private static string Duration(int minutes)
    {
        var hours = (minutes / 60).ToString(CultureInfo.InvariantCulture);
        var rest = (minutes % 60).ToString(CultureInfo.InvariantCulture);

        return minutes < 60 ? $"{rest} хв"
            : minutes % 60 == 0 ? $"{hours} год"
            : $"{hours} год {rest} хв";
    }
}
