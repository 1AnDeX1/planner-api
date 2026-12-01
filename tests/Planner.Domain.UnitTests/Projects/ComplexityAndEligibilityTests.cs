using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class ComplexityAndEligibilityTests
{
    private static ComplexityMapping Mapping(params ComplexityRule[] rules)
        => ComplexityMapping.Create(ComplexitySource.Manual, null, rules);

    [Fact]
    public void Empty_HasNoRulesAndMapsNothing()
    {
        ComplexityMapping.Empty.Rules.ShouldBeEmpty();
        ComplexityMapping.Empty.Source.ShouldBe(ComplexitySource.Auto);
        ComplexityMapping.Empty.Map(3).ShouldBeNull();
    }

    [Fact]
    public void Map_IsInclusiveOnBothEnds()
    {
        var mapping = Mapping(new ComplexityRule(0, 1, 2), new ComplexityRule(2, 2, 4), new ComplexityRule(3, 5, 6));

        mapping.Map(0).ShouldBe(2);
        mapping.Map(1).ShouldBe(2);
        mapping.Map(2).ShouldBe(4);
        mapping.Map(3).ShouldBe(6);
        mapping.Map(5).ShouldBe(6);
    }

    [Fact]
    public void Map_OutsideRangesOrNull_ReturnsNull()
    {
        var mapping = Mapping(new ComplexityRule(1, 2, 3), new ComplexityRule(5, 8, 7));

        mapping.Map(0.5m).ShouldBeNull();
        mapping.Map(3).ShouldBeNull();
        mapping.Map(8.01m).ShouldBeNull();
        mapping.Map(null).ShouldBeNull();
    }

    [Fact]
    public void Map_SupportsFractionalStoryPoints()
        => Mapping(new ComplexityRule(0.5m, 1.5m, 2)).Map(1.5m).ShouldBe(2);

    [Fact]
    public void Rules_AreOrderedByLowerBound()
    {
        var mapping = Mapping(new ComplexityRule(5, 8, 7), new ComplexityRule(1, 2, 3));

        mapping.Rules.Select(r => r.From).ShouldBe([1m, 5m]);
    }

    [Fact]
    public void TryCreate_OverlappingRanges_Overlap()
    {
        var ok = ComplexityMapping.TryCreate(
            ComplexitySource.Manual,
            null,
            [new ComplexityRule(1, 3, 2), new ComplexityRule(3, 5, 4)],
            out _,
            out var violations);

        ok.ShouldBeFalse();
        violations.ShouldContain(new Violation("rules[1].from", "overlap"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void TryCreate_LevelOutsideOneToTen_OutOfRange(int level)
    {
        var ok = ComplexityMapping.TryCreate(ComplexitySource.Manual, null, [new ComplexityRule(1, 2, level)], out _, out var violations);

        ok.ShouldBeFalse();
        violations.ShouldContain(new Violation("rules[0].level", "out_of_range"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void TryCreate_LevelOnTheBoundary_IsValid(int level)
        => ComplexityMapping.TryCreate(ComplexitySource.Manual, null, [new ComplexityRule(1, 2, level)], out _, out _).ShouldBeTrue();

    [Fact]
    public void TryCreate_FromAboveTo_Invalid()
    {
        ComplexityMapping.TryCreate(ComplexitySource.Manual, null, [new ComplexityRule(4, 2, 3)], out _, out var violations).ShouldBeFalse();

        violations.ShouldContain(new Violation("rules[0].to", "invalid"));
    }

    [Fact]
    public void TryCreate_MoreThanFiftyRules_OutOfRange()
    {
        var rules = Enumerable.Range(0, 51).Select(i => new ComplexityRule(i * 2, i * 2 + 1, 5)).ToArray();

        ComplexityMapping.TryCreate(ComplexitySource.Auto, null, rules, out _, out var violations).ShouldBeFalse();

        violations.ShouldContain(new Violation("rules", "out_of_range"));
        ComplexityMapping.TryCreate(ComplexitySource.Auto, null, rules.Take(50), out _, out _).ShouldBeTrue();
    }

    [Fact]
    public void Create_Invalid_ThrowsDomainException()
        => Should.Throw<DomainException>(() => Mapping(new ComplexityRule(1, 2, 0)));

    [Fact]
    public void Equality_IsStructural()
    {
        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var a = ComplexityMapping.Create(ComplexitySource.Auto, at, [new ComplexityRule(1, 2, 3)]);
        var b = ComplexityMapping.Create(ComplexitySource.Auto, at, [new ComplexityRule(1, 2, 3)]);

        a.ShouldBe(b);
        a.ShouldNotBe(ComplexityMapping.Create(ComplexitySource.Manual, at, [new ComplexityRule(1, 2, 3)]));
        a.ShouldNotBe(ComplexityMapping.Create(ComplexitySource.Auto, at, [new ComplexityRule(1, 2, 4)]));
        a.ShouldNotBe(ComplexityMapping.Empty);
    }

    [Fact]
    public void EligibilityDefault_IsTenMinutesAndFourResolutions()
    {
        EligibilitySettings.Default.MinTargetMinutes.ShouldBe(10);
        EligibilitySettings.Default.ExcludedResolutions.ShouldBe(["Won't Fix", "Duplicate", "Cannot Reproduce", "Won't Do"]);
    }

    [Fact]
    public void EligibilityCreate_NegativeMinutes_Throws()
        => Should.Throw<DomainException>(() => EligibilitySettings.Create(-1, []));

    [Fact]
    public void EligibilityEquality_IsStructural()
    {
        EligibilitySettings.Create(10, ["a", "b"]).ShouldBe(EligibilitySettings.Create(10, ["a", "b"]));
        EligibilitySettings.Create(10, ["a", "b"]).ShouldNotBe(EligibilitySettings.Create(10, ["a"]));
        EligibilitySettings.Create(10, ["a"]).ShouldNotBe(EligibilitySettings.Create(11, ["a"]));
    }
}
