using Planner.Domain.Text;

namespace Planner.Domain.UnitTests.Text;

public class ConceptNormalizerTests
{
    [Theory]
    [InlineData("Payment", "payment")]
    [InlineData("  Excel   Export  ", "excel export")]
    [InlineData("e-mail", "e mail")]
    [InlineData("Автентифікація", "автентифікація")]
    [InlineData("OAuth2 login!", "oauth2 login")]
    [InlineData("--", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize_LowerCaseLettersDigitsAndSingleSpaces(string? raw, string expected)
        => ConceptNormalizer.Normalize(raw).ShouldBe(expected);

    [Fact]
    public void NormalizeAll_DropsBlanksAndRepeats_KeepsTheOrder_AndStopsAtEight()
    {
        var result = ConceptNormalizer.NormalizeAll(["B", "a", "b", "", "c", "D", "e", "f", "g", "h", "i", "j"]);

        result.ShouldBe(["b", "a", "c", "d", "e", "f", "g", "h"]);
    }

    [Fact]
    public void NormalizeAll_ADroppedBlankDoesNotCountTowardsTheLimit()
        => ConceptNormalizer.NormalizeAll([null, "a", "  ", "b"]).ShouldBe(["a", "b"]);

    [Fact]
    public void NormalizeAll_ATooLongConcept_IsDropped()
        => ConceptNormalizer.NormalizeAll([new string('a', 61), new string('b', 60)]).ShouldBe([new string('b', 60)]);
}
