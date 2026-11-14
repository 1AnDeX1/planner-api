using Planner.Domain.Issues;
using Planner.Domain.Text;

namespace Planner.Domain.UnitTests.Issues;

public class FeatureNormalizerTests
{
    [Theory]
    [InlineData(" Story ", "story")]
    [InlineData("BUG", "bug")]
    [InlineData("Sub-Task", "sub-task")]
    [InlineData("story", "story")]
    public void NormalizeType_TrimsAndLowerCases(string raw, string expected)
        => FeatureNormalizer.NormalizeType(raw).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeType_BlankIsNull(string? raw)
        => FeatureNormalizer.NormalizeType(raw).ShouldBeNull();

    [Fact]
    public void NormalizeSet_TrimsLowerCasesAndDropsBlanksAndDuplicates()
    {
        var set = FeatureNormalizer.NormalizeSet([" CSV ", "csv", "Excel", "", "   ", "EXCEL", "tax"]);

        set.OrderBy(x => x, StringComparer.Ordinal).ShouldBe(["csv", "excel", "tax"]);
    }

    [Fact]
    public void NormalizeSet_NullIsEmpty()
        => FeatureNormalizer.NormalizeSet(null).ShouldBeEmpty();

    [Fact]
    public void NormalizeSet_UsesOrdinalComparison()
    {
        var set = FeatureNormalizer.NormalizeSet(["a"]);

        set.Contains("a").ShouldBeTrue();
        set.Contains("A").ShouldBeFalse();
    }

    [Fact]
    public void DistinctTokens_KeepsEachTokenOnce()
    {
        var tokens = FeatureNormalizer.DistinctTokens("Export export report", "Report of the export");

        tokens.OrderBy(x => x, StringComparer.Ordinal).ShouldBe(["export", "report"]);
    }

    [Fact]
    public void DistinctTokens_AreTheTokensOfTheTokenizer()
    {
        const string title = "Fix login redirect after token refresh";
        const string description = "The redirect loops";

        FeatureNormalizer.DistinctTokens(title, description)
            .ShouldBe(Tokenizer.Tokenize(title, description).ToHashSet(StringComparer.Ordinal), ignoreOrder: true);
    }

    [Fact]
    public void DistinctTokens_NoDescription_UsesTheTitleOnly()
        => FeatureNormalizer.DistinctTokens("Add pagination", null).OrderBy(x => x, StringComparer.Ordinal).ShouldBe(["add", "pagination"]);
}
