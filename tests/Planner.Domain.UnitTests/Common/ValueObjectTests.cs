using Planner.Domain.Common;

namespace Planner.Domain.UnitTests.Common;

public class ValueObjectTests
{
    private sealed class Money : ValueObject
    {
        private readonly decimal _amount;
        private readonly string _currency;

        public Money(decimal amount, string currency)
        {
            _amount = amount;
            _currency = currency;
        }

        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return _amount;
            yield return _currency;
        }
    }

    private sealed class Weight : ValueObject
    {
        private readonly decimal _amount;
        private readonly string _unit;

        public Weight(decimal amount, string unit)
        {
            _amount = amount;
            _unit = unit;
        }

        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return _amount;
            yield return _unit;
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
