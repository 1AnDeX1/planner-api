using System.Text;
using System.Text.Json;

namespace Planner.Infrastructure.Trackers.Jira.Text;

/// <summary>
/// Atlassian Document Format (the description of an issue in REST API v3) to plain text. The tokenizer needs words, not layout:
/// a mention is dropped completely (so that the name of a person never becomes a token), so are media, cards and emoji.
/// A document that is missing or cannot be read gives an empty string, never an error.
/// </summary>
internal static partial class AdfToPlainText
{
    private const int MaxDepth = 64;

    private static readonly HashSet<string> BlockNodes = new(StringComparer.Ordinal)
    {
        "paragraph", "heading", "blockquote", "panel", "codeBlock", "listItem", "tableRow", "rule",
    };

    private static readonly HashSet<string> CellNodes = new(StringComparer.Ordinal) { "tableCell", "tableHeader" };

    private static readonly HashSet<string> SkippedNodes = new(StringComparer.Ordinal)
    {
        "mention", "media", "mediaSingle", "mediaGroup", "mediaInline", "inlineCard", "blockCard", "embedCard", "emoji",
    };

    public static string Convert(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        Walk(root, text, 0);
        return Tidy(text.ToString());
    }

    private static void Walk(JsonElement node, StringBuilder text, int depth)
    {
        if (node.ValueKind != JsonValueKind.Object || depth > MaxDepth)
        {
            return;
        }

        var type = node.TryGetProperty("type", out var typeProperty) && typeProperty.ValueKind == JsonValueKind.String
            ? typeProperty.GetString()
            : null;

        switch (type)
        {
            case "text":
                if (node.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString());
                }

                return;
            case "hardBreak":
                text.Append('\n');
                return;
        }

        if (type is not null && SkippedNodes.Contains(type))
        {
            return;
        }

        // Block, cell and unknown nodes alike: the text of the children first, then what ends the node.
        var start = text.Length;
        if (node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in content.EnumerateArray())
            {
                Walk(child, text, depth + 1);
            }
        }

        if (type is not null && BlockNodes.Contains(type))
        {
            text.Append('\n');
        }
        else if (type is not null && CellNodes.Contains(type))
        {
            // A cell holds paragraphs, but the cells of a row belong on one line: the line breaks of its paragraphs go.
            while (text.Length > start && text[^1] == '\n')
            {
                text.Length--;
            }

            text.Append(' ');
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[ 	]{2,}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial System.Text.RegularExpressions.Regex Spaces();

    /// <summary>Runs of blanks become one, empty lines go, every line and the whole text are trimmed.</summary>
    private static string Tidy(string text)
    {
        var lines = text.Split('\n')
            .Select(line => Spaces().Replace(line, " ").Trim())
            .Where(line => line.Length > 0);
        return string.Join('\n', lines).Trim();
    }
}
