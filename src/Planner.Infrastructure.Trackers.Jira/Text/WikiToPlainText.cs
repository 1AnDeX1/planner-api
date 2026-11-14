using System.Text.RegularExpressions;

namespace Planner.Infrastructure.Trackers.Jira.Text;

/// <summary>
/// Jira wiki markup (what the changelog keeps of an old description) to plain text. An approximation on purpose: the tokenizer
/// needs the words, not the exact text. Mentions are dropped so that no name of a person survives.
/// </summary>
internal static partial class WikiToPlainText
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    public static string Convert(string? markup)
    {
        if (string.IsNullOrWhiteSpace(markup))
        {
            return string.Empty;
        }

        var text = markup.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        try
        {
            text = Mention().Replace(text, string.Empty);
            text = Macro().Replace(text, string.Empty);
            text = Image().Replace(text, string.Empty);
            text = LinkWithText().Replace(text, "$1");
            text = BareLink().Replace(text, string.Empty);

            var lines = text.Split('\n').Select(CleanLine).Where(line => line.Length > 0);
            return string.Join('\n', lines).Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: better a rough text than none.
            return markup.Trim();
        }
    }

    private static string CleanLine(string line)
    {
        var text = line.Trim();

        if (Rule().IsMatch(text))
        {
            return string.Empty;
        }

        text = Heading().Replace(text, string.Empty);
        text = Quote().Replace(text, string.Empty);
        text = ListMarker().Replace(text, string.Empty);

        if (text.StartsWith('|'))
        {
            text = TableBars().Replace(text, " ");
        }

        text = Mono().Replace(text, "$1");
        text = Emphasis('*').Replace(text, "$1");
        text = Emphasis('_').Replace(text, "$1");
        text = Emphasis('+').Replace(text, "$1");
        text = Emphasis('-').Replace(text, "$1");
        text = Spaces().Replace(text, " ");
        return text.Trim();
    }

    private static Regex Emphasis(char marker) => marker switch
    {
        '*' => StrongRegex(),
        '_' => ItalicRegex(),
        '+' => UnderlineRegex(),
        _ => StrikeRegex(),
    };

    // [~accountid:...] and the old [~name]
    [GeneratedRegex(@"\[~[^\]]*\]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Mention();

    // {code}, {code:java}, {noformat}, {quote}, {panel:title=x}, {color:red}, {color}: the tag goes, the content stays
    [GeneratedRegex(@"\{(?:code|noformat|quote|panel|color)(?::[^}\n]*)?\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Macro();

    [GeneratedRegex(@"!\S+?\.(?:png|jpe?g|gif|bmp|svg|webp)(?:\|[^!\n]*)?!", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\]|\n]+)\|[^\]\n]*\]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinkWithText();

    [GeneratedRegex(@"\[(?:[a-z][a-z0-9+.-]*://|mailto:)[^\]\n]*\]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BareLink();

    [GeneratedRegex(@"^-{4,}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Rule();

    [GeneratedRegex(@"^h[1-6]\.\s*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^bq\.\s*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Quote();

    [GeneratedRegex(@"^(?:[*#-]+)\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"\|+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TableBars();

    [GeneratedRegex(@"\{\{(.+?)\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Mono();

    [GeneratedRegex(@"(?<![\w*])\*(\S(?:.*?\S)?)\*(?![\w*])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StrongRegex();

    [GeneratedRegex(@"(?<![\w_])_(\S(?:.*?\S)?)_(?![\w_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ItalicRegex();

    [GeneratedRegex(@"(?<![\w+])\+(\S(?:.*?\S)?)\+(?![\w+])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnderlineRegex();

    [GeneratedRegex(@"(?<![\w-])-(\S(?:.*?\S)?)-(?![\w-])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StrikeRegex();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Spaces();
}
