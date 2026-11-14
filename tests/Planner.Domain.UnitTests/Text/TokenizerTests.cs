using Planner.Domain.Text;

namespace Planner.Domain.UnitTests.Text;

public class TokenizerTests
{
    public static TheoryData<string, string[]> PlanTable() => new()
    {
        { "Налаштувати експорт звітів у CSV", ["налаштувати", "експорт", "звітів", "csv"] },
        { "Export report to CSV fails for large files", ["export", "report", "csv", "fails", "large", "files"] },
        { "Fix login redirect after token refresh", ["fix", "login", "redirect", "after", "token", "refresh"] },
        { "Оновити сторінку входу та редірект після входу", ["оновити", "сторінку", "входу", "редірект", "після", "входу"] },
        { "Add pagination to the issues list", ["add", "pagination", "issues", "list"] },
        { "Експорт великих звітів у CSV працює повільно", ["експорт", "великих", "звітів", "csv", "працює", "повільно"] },
    };

    [Fact]
    public void Version_IsOne()
        => Tokenizer.Version.ShouldBe(1);

    [Theory]
    [MemberData(nameof(PlanTable))]
    public void Tokenize_PlanTable_ReturnsTokensInTextOrder(string summary, string[] expected)
        => Tokenizer.Tokenize(summary, null).ShouldBe(expected);

    [Fact]
    public void Tokenize_EmptyText_ReturnsNoTokens()
    {
        Tokenizer.Tokenize(string.Empty, null).ShouldBeEmpty();
        Tokenizer.Tokenize(string.Empty, string.Empty).ShouldBeEmpty();
    }

    [Fact]
    public void Tokenize_Apostrophe_SplitsAndDropsShortParts()
        => Tokenizer.Tokenize("don't", null).ShouldBe(["don"]);

    [Fact]
    public void Tokenize_HyphenAndUnderscore_AreSeparators()
        => Tokenizer.Tokenize("Re-test_2", null).ShouldBe(["re", "test"]);

    [Fact]
    public void Tokenize_Digits_AreKept()
        => Tokenizer.Tokenize("API v2 returns 404", null).ShouldBe(["api", "v2", "returns", "404"]);

    [Fact]
    public void Tokenize_UpperCaseUnicode_IsLowered()
        => Tokenizer.Tokenize("ЗВІТ", null).ShouldBe(["звіт"]);

    [Fact]
    public void Tokenize_Description_FollowsTheSummary()
        => Tokenizer.Tokenize("Export report", "Fails for large files").ShouldBe(["export", "report", "fails", "large", "files"]);

    [Fact]
    public void Tokenize_SummaryAndDescriptionAreSeparatedByANewLine()
        => Tokenizer.Tokenize("report", "export").ShouldBe(["report", "export"]);

    [Fact]
    public void Tokenize_RepeatedTokens_AreKept()
        => Tokenizer.Tokenize("login login Login", null).ShouldBe(["login", "login", "login"]);

    [Fact]
    public void Tokenize_StopWordsAreRemovedCaseInsensitively()
        => Tokenizer.Tokenize("The Error IS In THIS Module", null).ShouldBe(["error", "module"]);

    [Fact]
    public void Tokenize_OneCharacterTokens_AreDropped()
        => Tokenizer.Tokenize("x y zz", null).ShouldBe(["zz"]);

    [Fact]
    public void Tokenize_NoStemming()
        => Tokenizer.Tokenize("reports reporting", null).ShouldBe(["reports", "reporting"]);

    [Fact]
    public void Tokenize_SupplementaryPlaneLetter_CountsAsOneCharacter()
    {
        // U+10400 DESERET CAPITAL LETTER LONG I is a single letter (two UTF-16 code units).
        Tokenizer.Tokenize("\U00010400", null).ShouldBeEmpty();
        Tokenizer.Tokenize("\U00010400\U00010400", null).Length.ShouldBe(1);
    }

    [Fact]
    public void Tokenize_MoreThanMaxTokens_KeepsTheFirstOnes()
    {
        var words = Enumerable.Range(0, Tokenizer.MaxTokens + 500).Select(i => $"word{i}");

        var tokens = Tokenizer.Tokenize(string.Join(' ', words), null);

        tokens.Length.ShouldBe(Tokenizer.MaxTokens);
        tokens[0].ShouldBe("word0");
        tokens[^1].ShouldBe($"word{Tokenizer.MaxTokens - 1}");
    }

    [Fact]
    public void Tokenize_MaxTokens_CountsOnlyKeptTokens()
    {
        // Stop words and one-letter words do not use up the limit.
        var kept = Enumerable.Range(0, Tokenizer.MaxTokens + 10).Select(i => $"w{i} the a");

        Tokenizer.Tokenize(string.Join(' ', kept), null).Length.ShouldBe(Tokenizer.MaxTokens);
    }

    [Fact]
    public void MaxTokens_Is2000()
        => Tokenizer.MaxTokens.ShouldBe(2000);

    [Fact]
    public void StopWords_AreExactlyTheWordsOfThePlan()
    {
        string[] english =
        [
            "a", "an", "and", "are", "as", "at", "be", "by", "for", "from", "has", "have", "i", "in", "is", "it", "its",
            "of", "on", "or", "that", "the", "this", "to", "was", "were", "will", "with",
        ];
        string[] ukrainian =
        [
            "а", "або", "але", "б", "в", "вона", "вони", "воно", "він", "для", "до", "ж", "же", "з", "й", "його", "на",
            "не", "ні", "по", "та", "то", "у", "це", "цей", "ця", "ці", "чи", "що", "як", "і", "із",
        ];

        StopWords.All.Order(StringComparer.Ordinal).ShouldBe(english.Concat(ukrainian).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Tokenize_EveryStopWord_IsRemoved()
        => Tokenizer.Tokenize(string.Join(' ', StopWords.All), null).ShouldBeEmpty();
}
