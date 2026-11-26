using Planner.Infrastructure.Forecasting.Anthropic;

namespace Planner.Infrastructure.IntegrationTests.Anthropic;

/// <summary>The answer of the model is a JSON array of <c>{"id", "concepts"}</c>, or something that looks like one.</summary>
public class ConceptResponseParserTests
{
    [Fact]
    public void Parse_ANormalAnswer_GivesTheConceptsOfEveryTask()
    {
        var parsed = ConceptResponseParser.Parse("""[{"id": "1", "concepts": ["authentication", "login"]}, {"id": "2", "concepts": ["payment"]}]""");

        parsed.ShouldNotBeNull();
        parsed["1"].ShouldBe(["authentication", "login"]);
        parsed["2"].ShouldBe(["payment"]);
    }

    [Fact]
    public void Parse_AnAnswerInACodeFence_IsRead()
    {
        var parsed = ConceptResponseParser.Parse("```json\n[{\"id\": \"1\", \"concepts\": [\"excel export\"]}]\n```");

        parsed!["1"].ShouldBe(["excel export"]);
    }

    [Fact]
    public void Parse_TextAroundTheJson_IsIgnored()
    {
        var parsed = ConceptResponseParser.Parse("Here are the concepts you asked for:\n[{\"id\": \"1\", \"concepts\": [\"validation\"]}]\nHope this helps! [done]");

        parsed!["1"].ShouldBe(["validation"]);
    }

    [Fact]
    public void Parse_ABracketBeforeTheArray_IsSkipped()
    {
        var parsed = ConceptResponseParser.Parse("Task [1] and [2] are covered: [{\"id\": \"1\", \"concepts\": [\"validation\"]}]");

        parsed!["1"].ShouldBe(["validation"]);
    }

    [Fact]
    public void Parse_AnElementWithoutAnId_IsLeftOut()
    {
        var parsed = ConceptResponseParser.Parse("""[{"concepts": ["orphan"]}, {"id": "", "concepts": ["blank"]}, {"id": null, "concepts": ["null"]}, {"id": "2", "concepts": ["kept"]}]""");

        parsed!.Keys.ShouldBe(["2"]);
    }

    [Fact]
    public void Parse_ANumericId_IsReadAsItsText()
        => ConceptResponseParser.Parse("""[{"id": 3, "concepts": ["a"]}]""")!["3"].ShouldBe(["a"]);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("[{\"id\": \"1\", \"concepts\": [")]
    [InlineData("{\"id\": \"1\", \"concepts\": [\"a\"]}")]
    [InlineData("]...[")]
    public void Parse_NoJsonArray_IsNull(string text)
        => ConceptResponseParser.Parse(text).ShouldBeNull();

    [Fact]
    public void Parse_NullText_IsNull()
        => ConceptResponseParser.Parse(null).ShouldBeNull();

    [Fact]
    public void Parse_EmptyConcepts_GiveAnEmptyList()
    {
        var parsed = ConceptResponseParser.Parse("""[{"id": "1", "concepts": []}, {"id": "2"}, {"id": "3", "concepts": "payment"}]""");

        parsed!["1"].ShouldBeEmpty();
        parsed["2"].ShouldBeEmpty();
        parsed["3"].ShouldBeEmpty();
    }

    [Fact]
    public void Parse_MoreThanEightConcepts_KeepsTheFirstEight()
    {
        var parsed = ConceptResponseParser.Parse("""[{"id": "1", "concepts": ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"]}]""");

        parsed!["1"].ShouldBe(["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8"]);
    }

    [Fact]
    public void Parse_ConceptsAreNormalized_TheAnswerIsNotTrustedToBeInTheFormRequested()
    {
        var parsed = ConceptResponseParser.Parse("""[{"id": "1", "concepts": ["  Excel   Export ", "excel export", "E-mail", 42, null, "Payment!!", "", "   "]}]""");

        parsed!["1"].ShouldBe(["excel export", "e mail", "payment"]);
    }

    [Fact]
    public void Parse_ATrailingComma_IsTolerated()
        => ConceptResponseParser.Parse("""[{"id": "1", "concepts": ["a",],},]""")!["1"].ShouldBe(["a"]);
}
