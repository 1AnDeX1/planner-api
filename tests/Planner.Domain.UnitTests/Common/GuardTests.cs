using Planner.Domain.Common;

namespace Planner.Domain.UnitTests.Common;

public class GuardTests
{
    [Fact]
    public void NotNull_Null_ThrowsWithArgumentExpression()
    {
        string? name = null;

        var exception = Should.Throw<DomainException>(() => Guard.NotNull(name));

        exception.Message.ShouldContain("name");
    }

    [Fact]
    public void NotNull_Value_ReturnsIt()
        => Guard.NotNull("x").ShouldBe("x");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NotEmpty_BlankString_Throws(string? value)
        => Should.Throw<DomainException>(() => Guard.NotEmpty(value));

    [Fact]
    public void NotEmpty_EmptyGuid_Throws()
        => Should.Throw<DomainException>(() => Guard.NotEmpty(Guid.Empty));

    [Fact]
    public void NotEmpty_EmptyCollection_Throws()
        => Should.Throw<DomainException>(() => Guard.NotEmpty(new List<int>()));

    [Fact]
    public void NotEmpty_NonEmptyCollection_ReturnsIt()
    {
        var list = new List<int> { 1 };

        Guard.NotEmpty(list).ShouldBeSameAs(list);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(10, true)]
    [InlineData(-1, false)]
    [InlineData(11, false)]
    public void InRange_Boundaries_AreInclusive(int value, bool valid)
    {
        if (valid)
        {
            Guard.InRange(value, 0, 10).ShouldBe(value);
        }
        else
        {
            Should.Throw<DomainException>(() => Guard.InRange(value, 0, 10));
        }
    }

    [Fact]
    public void Against_ViolatedCondition_ThrowsWithMessage()
        => Should.Throw<DomainException>(() => Guard.Against(true, "broken invariant")).Message.ShouldBe("broken invariant");

    [Fact]
    public void Against_HoldingCondition_DoesNothing()
        => Should.NotThrow(() => Guard.Against(false, "broken invariant"));
}
