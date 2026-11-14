using Planner.Domain.Text;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The texts of the generated issues. The similarity of plan 07 relies on them: two issues of one theme and language must
/// share tokens, issues of different themes almost none.
/// </summary>
public class ThemesTests
{
    private static readonly string[] ExpectedNames =
        ["auth", "export", "search", "billing", "notifications", "dashboard", "import", "permissions", "performance", "mobile", "api", "reports"];

    private static IEnumerable<string> AllTerms
        => Themes.All.SelectMany(theme => theme.EnglishTerms.Concat(theme.UkrainianTerms));

    [Fact]
    public void All_HasTheTwelveThemesOfThePlan()
        => Themes.All.Select(theme => theme.Name).ShouldBe(ExpectedNames);

    [Fact]
    public void Theme_HasThreeLabelsAndEightTermsPerLanguage()
    {
        foreach (var theme in Themes.All)
        {
            theme.Labels.Count.ShouldBe(3, theme.Name);
            theme.EnglishTerms.Count.ShouldBe(8, theme.Name);
            theme.UkrainianTerms.Count.ShouldBe(8, theme.Name);
        }
    }

    [Fact]
    public void Terms_AreDistinctAcrossAllThemesAndLanguages()
        => AllTerms.ShouldBeUnique();

    [Fact]
    public void Terms_AreSingleTokensForTheTokenizer()
    {
        foreach (var term in AllTerms)
        {
            Tokenizer.Tokenize(term, null).ShouldBe([term], term);
        }
    }

    [Fact]
    public void Terms_AreLanguageSpecific()
    {
        foreach (var theme in Themes.All)
        {
            theme.EnglishTerms.ShouldAllBe(term => IsEnglish(term), theme.Name);
            theme.UkrainianTerms.ShouldAllBe(term => IsUkrainian(term), theme.Name);
        }
    }

    private static bool IsEnglish(string term) => term.All(c => c is >= 'a' and <= 'z');

    private static bool IsUkrainian(string term) => term.All(c => c is >= 'а' and <= 'щ' or 'є' or 'і' or 'ї' or 'ь' or 'ю' or 'я');

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SummaryTemplates_HaveThreePerIssueKind(bool ukrainian)
    {
        foreach (var kind in Enum.GetValues<IssueKind>())
        {
            var templates = Themes.SummaryTemplates(kind, ukrainian);

            templates.Count.ShouldBe(3, $"{kind}, ukrainian={ukrainian}");
            templates.ShouldBeUnique();
            templates.ShouldAllBe(template => template.Contains("{a}") && template.Contains("{b}") && template.Contains("{x}"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SummaryTemplates_RenderedSummaryHasThreeTermsAndExactlyOneGenericWord(bool ukrainian)
    {
        var theme = Themes.All[0];
        var terms = ukrainian ? theme.UkrainianTerms : theme.EnglishTerms;

        foreach (var kind in Enum.GetValues<IssueKind>())
        {
            foreach (var template in Themes.SummaryTemplates(kind, ukrainian))
            {
                var summary = Themes.FillSummary(template, terms[0], terms[1], terms[2]);
                var tokens = Tokenizer.Tokenize(summary, null);

                // Terms of two different themes never collide, so a pair of such summaries shares at most that one generic word.
                tokens.Length.ShouldBe(4, summary);
                tokens.Where(token => !terms.Contains(token)).Count().ShouldBe(1, summary);
                char.IsUpper(summary[0]).ShouldBeTrue(summary);
            }
        }
    }

    [Fact]
    public void GenericWords_OfTheTemplates_NeverCoincideWithATermOfAnyTheme()
    {
        var terms = AllTerms.ToHashSet();

        foreach (var ukrainian in new[] { false, true })
        {
            foreach (var kind in Enum.GetValues<IssueKind>())
            {
                foreach (var template in Themes.SummaryTemplates(kind, ukrainian))
                {
                    // Fill the placeholders with words no theme has, so that only the generic word of the template is left.
                    var generic = Tokenizer.Tokenize(Themes.FillSummary(template, "qqa", "qqb", "qqx"), null).Except(["qqa", "qqb", "qqx"]);

                    generic.ShouldAllBe(word => !terms.Contains(word), template);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DescriptionTemplates_AreSentencesThatTakeTerms(bool ukrainian)
    {
        var templates = Themes.DescriptionTemplates(ukrainian);

        templates.Count.ShouldBeGreaterThanOrEqualTo(3);
        templates.ShouldBeUnique();
        templates.ShouldAllBe(template => template.Contains("{a}") && template.EndsWith('.'));
    }
}
