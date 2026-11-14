using System.Text.Json;
using Planner.Infrastructure.Trackers.Jira.Text;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

public class TextConversionTests
{
    private static string Adf(string json) => AdfToPlainText.Convert(B.El(json));

    private static string Para(string text) => $$"""{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}""";

    private static string Doc(params string[] nodes) => $$"""{"type":"doc","version":1,"content":[{{string.Join(',', nodes)}}]}""";

    // ---- ADF

    [Fact]
    public void Adf_Paragraphs_AreSeparatedByNewLines() => Adf(Doc(Para("Hello"), Para("World"))).ShouldBe("Hello\nWorld");

    [Fact]
    public void Adf_Heading_IsAPlainLine()
        => Adf(Doc("""{"type":"heading","attrs":{"level":2},"content":[{"type":"text","text":"Title"}]}""", Para("Body"))).ShouldBe("Title\nBody");

    [Fact]
    public void Adf_BulletList_GivesOneLinePerItem()
        => Adf(Doc("""{"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"one"}]}]},{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"two"}]}]}]}"""))
            .ShouldBe("one\ntwo");

    [Fact]
    public void Adf_CodeBlock_KeepsItsText()
        => Adf(Doc("""{"type":"codeBlock","attrs":{"language":"csharp"},"content":[{"type":"text","text":"var x = 1;"}]}""")).ShouldBe("var x = 1;");

    [Fact]
    public void Adf_HardBreak_IsANewLine()
        => Adf(Doc("""{"type":"paragraph","content":[{"type":"text","text":"a"},{"type":"hardBreak"},{"type":"text","text":"b"}]}""")).ShouldBe("a\nb");

    [Fact]
    public void Adf_Table_SeparatesCellsByASpaceAndRowsByNewLines()
        => Adf(Doc("""{"type":"table","content":[{"type":"tableRow","content":[{"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"A"}]}]},{"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"B"}]}]}]},{"type":"tableRow","content":[{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"1"}]}]},{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"2"}]}]}]}]}"""))
            .ShouldBe("A B\n1 2");

    [Fact]
    public void Adf_Mention_IsDroppedCompletely_SoNoNameBecomesAToken()
        => Adf(Doc("""{"type":"paragraph","content":[{"type":"text","text":"Ask "},{"type":"mention","attrs":{"id":"acc-1","text":"@Olena Kovalenko"}},{"type":"text","text":" about it"}]}"""))
            .ShouldBe("Ask about it");

    [Fact]
    public void Adf_MediaCardsAndEmoji_AreSkipped()
        => Adf(Doc(
                """{"type":"mediaSingle","content":[{"type":"media","attrs":{"id":"x","type":"file","collection":"c"}}]}""",
                """{"type":"paragraph","content":[{"type":"text","text":"see "},{"type":"inlineCard","attrs":{"url":"https://example.com"}},{"type":"emoji","attrs":{"shortName":":smile:","text":"😄"}},{"type":"text","text":"done"}]}"""))
            .ShouldBe("see done");

    [Fact]
    public void Adf_NestedNodes_GiveTheTextOfTheirDescendants()
        => Adf(Doc("""{"type":"panel","attrs":{"panelType":"info"},"content":[{"type":"blockquote","content":[{"type":"paragraph","content":[{"type":"text","text":"deep"}]}]}]}""")).ShouldBe("deep");

    [Fact]
    public void Adf_UnknownNode_GivesTheTextOfItsChildren()
        => Adf(Doc("""{"type":"somethingNew","content":[{"type":"paragraph","content":[{"type":"text","text":"still here"}]}]}""")).ShouldBe("still here");

    [Fact]
    public void Adf_EmptyDocument_IsEmpty() => Adf("""{"type":"doc","version":1,"content":[]}""").ShouldBeEmpty();

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"just a string\"")]
    [InlineData("42")]
    public void Adf_NotADocument_IsEmpty_NotAnError(string json) => Adf(json).ShouldBeEmpty();

    [Fact]
    public void Adf_Missing_IsEmpty() => AdfToPlainText.Convert(null).ShouldBeEmpty();

    [Fact]
    public void Adf_VeryDeepDocument_DoesNotOverflowTheStack()
    {
        var deep = string.Concat(Enumerable.Repeat("""{"type":"blockquote","content":[""", 500)) + Para("x") + string.Concat(Enumerable.Repeat("]}", 500));

        using var document = System.Text.Json.JsonDocument.Parse(Doc(deep), new System.Text.Json.JsonDocumentOptions { MaxDepth = 4000 });

        Should.NotThrow(() => AdfToPlainText.Convert(document.RootElement));
    }

    [Fact]
    public void Adf_Fixture_IsReadAsTheNoteSays()
    {
        var document = Fixtures.Json("description-adf.json");

        AdfToPlainText.Convert(JsonSerializer.Deserialize<JsonElement>(document.ToJsonString())).ShouldBe(
            "Export fails\nSteps\nopen the report\npress export\nThe file is empty. Expected rows.\nvar x = 1;");
    }

    // ---- Wiki markup

    [Theory]
    [InlineData("h1. Title", "Title")]
    [InlineData("h3.   Spaced", "Spaced")]
    [InlineData("* item one\n* item two", "item one\nitem two")]
    [InlineData("# first\n# second", "first\nsecond")]
    [InlineData("** nested\n- dash", "nested\ndash")]
    [InlineData("*bold* and _italic_ and +under+ and -strike- and {{mono}}", "bold and italic and under and strike and mono")]
    [InlineData("[the docs|http://example.com/x] are here", "the docs are here")]
    [InlineData("see [http://example.com/x] now", "see now")]
    [InlineData("before !screenshot.png! after", "before after")]
    [InlineData("!thumb.jpg|thumbnail!", "")]
    [InlineData("Wow! It works!", "Wow! It works!")]
    [InlineData("{code:java}int x = 1;{code}", "int x = 1;")]
    [InlineData("{noformat}raw text{noformat}", "raw text")]
    [InlineData("{quote}said so{quote}", "said so")]
    [InlineData("{panel:title=Note|borderStyle=dashed}body{panel}", "body")]
    [InlineData("{color:red}red{color} words", "red words")]
    [InlineData("[~accountid:5b10ac8d82e05b22cc7d4ef5] please look", "please look")]
    [InlineData("[~jsmith] and [~accountid:abc] ping", "and ping")]
    [InlineData("snake_case_name and a - b - c", "snake_case_name and a - b - c")]
    [InlineData("||h1||h2||\n|c1|c2|", "h1 h2\nc1 c2")]
    [InlineData("bq. quoted", "quoted")]
    [InlineData("text\n----\nmore", "text\nmore")]
    [InlineData("line one\r\nline two", "line one\nline two")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Wiki_Markup_BecomesPlainText(string markup, string expected) => WikiToPlainText.Convert(markup).ShouldBe(expected);

    [Fact]
    public void Wiki_Null_IsEmpty() => WikiToPlainText.Convert(null).ShouldBeEmpty();

    [Fact]
    public void Wiki_AMention_NeverSurvives()
        => WikiToPlainText.Convert("Hi [~accountid:5b10ac8d82e05b22cc7d4ef5], thanks").ShouldNotContain("5b10ac8d82e05b22cc7d4ef5");
}
