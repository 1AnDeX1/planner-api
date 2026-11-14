using Planner.Domain.Common;

namespace Planner.Domain.UnitTests.Common;

public class ValueObjectTests
{
    private sealed class Money(decimal amount, string currency) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return amount;
            yield return currency;
        }
    }

    private sealed class Weight(decimal amount, string unit) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return amount;
            yield return unit;
        }
    }

    [Fact]
    public void Equals_SameComponents_IsTrueWithSameHashCode()
    {
        var a = new Money(10m, "UAH");
        var b = new Money(10m, "UAH");

        a.ShouldBe(b);
        (a == b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Fact]
    public void Equals_DifferentComponents_IsFalse()
        => (new Money(10m, "UAH") != new Money(10m, "EUR")).ShouldBeTrue();

    [Fact]
    public void Equals_SameComponentsDifferentType_IsFalse()
        => new Money(1m, "x").Equals(new Weight(1m, "x")).ShouldBeFalse();

    [Fact]
    public void Equals_Null_IsFalse()
        => new Money(1m, "x").Equals(null).ShouldBeFalse();
}
