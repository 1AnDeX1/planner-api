using System.Text;

namespace Planner.Infrastructure.Trackers.Jira.Text;

/// <summary>
/// Plain text to the Atlassian Document Format (the description of an issue to be created): blank lines separate paragraphs, a single
/// line break inside a paragraph is a <c>hardBreak</c>. A text node of ADF must not be empty, so empty lines produce none. Nothing of the
/// text is read as markup.
/// </summary>
internal static class PlainTextToAdf
{
    /// <summary>The document, or null when the text has nothing but blanks (the field is then left out).</summary>
    public static AdfDocument? Convert(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var paragraphs = new List<AdfNode>();
        var inline = new List<AdfNode>();

        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = Printable(raw);
            if (string.IsNullOrWhiteSpace(line))
            {
                Close();
                continue;
            }

            if (inline.Count > 0)
            {
                inline.Add(new AdfNode("hardBreak"));
            }

            inline.Add(new AdfNode("text", Text: line));
        }

        Close();
        return paragraphs.Count == 0 ? null : new AdfDocument(paragraphs);

        void Close()
        {
            if (inline.Count > 0)
            {
                paragraphs.Add(new AdfNode("paragraph", Content: [.. inline]));
                inline.Clear();
            }
        }
    }

    // Control characters other than the tab have no place in a text node.
    private static string Printable(string line)
    {
        var text = new StringBuilder(line.Length);
        foreach (var c in line.Where(c => c == '\t' || !char.IsControl(c)))
        {
            text.Append(c);
        }

        return text.ToString().TrimEnd();
    }
}

/// <summary>The root of a document of ADF: always <c>version 1</c> and <c>type "doc"</c>.</summary>
internal sealed record AdfDocument(IReadOnlyList<AdfNode> Content, int Version = 1, string Type = "doc");

internal sealed record AdfNode(string Type, string? Text = null, IReadOnlyList<AdfNode>? Content = null);
