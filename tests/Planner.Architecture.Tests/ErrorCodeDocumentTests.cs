using System.Text.RegularExpressions;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>
/// docs/error-codes.md is the list the client translates from. This reads the sources of <c>src</c>, collects the codes they can answer with
/// and compares them with the document, in both directions for the codes of a problem and from the code to the document for field codes.
/// A code is found where the sources write it: a <c>…Code…</c> constant, the literal of <c>Error.…("…")</c>, <c>WithErrorCode("…")</c> or the
/// value of a field in a dictionary of field errors. A code built any other way is not seen here.
/// </summary>
public partial class ErrorCodeDocumentTests
{
    private static readonly string DocumentPath = Path.Combine(Repository.Root, "docs", "error-codes.md");

    /// <summary>The documents are not part of the repository: a checkout without them skips these tests.</summary>
    private static string Document
    {
        get
        {
            Assert.SkipUnless(File.Exists(DocumentPath), "docs/error-codes.md is not in this checkout");
            return File.ReadAllText(DocumentPath);
        }
    }

    [Fact]
    public void EveryProblemCodeOfTheSources_HasARowInTheDocument()
    {
        var codes = ProblemCodes();

        codes.Count.ShouldBeGreaterThan(40, "the scan found too few codes to prove anything");
        codes.Except(DocumentedProblemCodes()).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("add a row for each of these to the first table of docs/error-codes.md");
    }

    [Fact]
    public void EveryRowOfTheDocument_NamesACodeOfTheSources()
    {
        var rows = DocumentedProblemCodes();

        rows.Count.ShouldBeGreaterThan(40);
        rows.Except(ProblemCodes()).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("the first table of docs/error-codes.md has rows for codes that no source writes");
    }

    [Fact]
    public void EveryFieldCodeOfTheSources_IsInTheDocument()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Sources())
        {
            Collect(codes, WithErrorCode(), source);
            Collect(codes, FieldValue(), source);
            codes.UnionWith(CodeConstant().Matches(source).Select(match => match.Groups[1].Value).Where(value => !value.Contains('.') && value.Contains('_')));
        }

        codes.Count.ShouldBeGreaterThan(15, "the scan found too few field codes to prove anything");
        codes.Where(code => !Document.Contains($"`{code}`", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("name each of these field codes in docs/error-codes.md");
    }

    /// <summary>The codes of problems: <c>area.reason</c>, and the three that have no area.</summary>
    private static HashSet<string> ProblemCodes()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Sources())
        {
            codes.UnionWith(CodeConstant().Matches(source).Select(match => match.Groups[1].Value)
                .Where(value => value.Contains('.') || value is "unexpected" or "stale"));
            Collect(codes, ErrorFactory(), source);
        }

        return codes;
    }

    private static HashSet<string> DocumentedProblemCodes()
    {
        var table = Document[..Document.IndexOf("\n## ", StringComparison.Ordinal)];
        return TableRow().Matches(table).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<string> Sources()
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}Migrations{separator}", StringComparison.Ordinal))
            .Select(File.ReadAllText);
    }

    private static void Collect(HashSet<string> codes, Regex pattern, string source)
        => codes.UnionWith(pattern.Matches(source).Select(match => match.Groups[1].Value));

    [GeneratedRegex("""const\s+string\s+\w*Code\w*\s*=\s*"([a-z_]+(?:\.[a-z_]+)?)"\s*;""")]
    private static partial Regex CodeConstant();

    [GeneratedRegex("""(?:\bError\.(?:Validation|NotFound|Conflict|Forbidden|Unauthorized|ExternalService|Unexpected)|\bnew\s+Error)\(\s*"([a-z_]+(?:\.[a-z_]+)?)"[,)]""")]
    private static partial Regex ErrorFactory();

    [GeneratedRegex("""WithErrorCode\(\s*"([a-z_]+)"\s*\)""")]
    private static partial Regex WithErrorCode();

    [GeneratedRegex("""\[(?:"\w+"|[A-Z]\w*(?:\.\w+)?)\]\s*=\s*\[\s*"([a-z_]+)"\s*\]""")]
    private static partial Regex FieldValue();

    [GeneratedRegex("""(?m)^\|\s*`([a-z_]+(?:\.[a-z_]+)?)`\s*\|""")]
    private static partial Regex TableRow();
}
