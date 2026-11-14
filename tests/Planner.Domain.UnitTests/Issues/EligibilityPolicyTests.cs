using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Issues;

public class EligibilityPolicyTests
{
    private static readonly DateTimeOffset Completed = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);

    private static readonly EligibilitySettings Settings = EligibilitySettings.Create(10, ["Won't Fix", "Duplicate"]);

    private static IssueFacts Valid() => new(Completed, true, 120, "Done", SnapshotQuality.Reliable);

    private static (bool IsEligible, IneligibleReason? Reason) Evaluate(IssueFacts facts, EligibilitySettings? settings = null)
        => EligibilityPolicy.Evaluate(facts, settings ?? Settings);

    [Fact]
    public void Evaluate_ValidIssue_IsEligible()
    {
        var (isEligible, reason) = Evaluate(Valid());

        isEligible.ShouldBeTrue();
        reason.ShouldBeNull();
    }

    [Fact]
    public void Evaluate_NotCompleted_IsNotCompleted()
        => Evaluate(Valid() with { CompletedAt = null }).ShouldBe((false, IneligibleReason.NotCompleted));

    [Fact]
    public void Evaluate_NoTimeline_IsNoHistory()
        => Evaluate(Valid() with { HasTimeline = false }).ShouldBe((false, IneligibleReason.NoHistory));

    [Fact]
    public void Evaluate_ZeroActiveMinutes_IsNoInWorkTime()
        => Evaluate(Valid() with { ActiveMinutes = 0 }).ShouldBe((false, IneligibleReason.NoInWorkTime));

    [Fact]
    public void Evaluate_BelowThreshold_IsBelowMinThreshold()
        => Evaluate(Valid() with { ActiveMinutes = 9 }).ShouldBe((false, IneligibleReason.BelowMinThreshold));

    [Fact]
    public void Evaluate_ExactlyTheThreshold_IsEligible()
        => Evaluate(Valid() with { ActiveMinutes = 10 }).IsEligible.ShouldBeTrue();

    [Fact]
    public void Evaluate_ExcludedResolution_IsExcludedResolution()
        => Evaluate(Valid() with { Resolution = "Duplicate" }).ShouldBe((false, IneligibleReason.ExcludedResolution));

    [Theory]
    [InlineData("duplicate")]
    [InlineData("DUPLICATE")]
    [InlineData("  Duplicate  ")]
    [InlineData("won't fix")]
    public void Evaluate_ExcludedResolution_IgnoresCaseAndSurroundingSpaces(string resolution)
        => Evaluate(Valid() with { Resolution = resolution }).Reason.ShouldBe(IneligibleReason.ExcludedResolution);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Fixed")]
    [InlineData("Duplicated")]
    public void Evaluate_OtherResolution_IsAllowed(string? resolution)
        => Evaluate(Valid() with { Resolution = resolution }).IsEligible.ShouldBeTrue();

    [Fact]
    public void Evaluate_NoExcludedResolutionsConfigured_AllowsAnyResolution()
        => Evaluate(Valid() with { Resolution = "Duplicate" }, EligibilitySettings.Create(10, [])).IsEligible.ShouldBeTrue();

    [Fact]
    public void Evaluate_InconsistentSnapshot_IsSnapshotInconsistent()
        => Evaluate(Valid() with { SnapshotQuality = SnapshotQuality.Inconsistent }).ShouldBe((false, IneligibleReason.SnapshotInconsistent));

    [Theory]
    [InlineData(SnapshotQuality.Reliable)]
    [InlineData(SnapshotQuality.Reconstructed)]
    [InlineData(SnapshotQuality.Unknown)]
    public void Evaluate_OtherSnapshotQualities_AreAllowed(SnapshotQuality quality)
        => Evaluate(Valid() with { SnapshotQuality = quality }).IsEligible.ShouldBeTrue();

    [Fact]
    public void Evaluate_SeveralViolations_ReportsTheFirstInOrder()
    {
        var everythingWrong = new IssueFacts(null, false, 0, "Duplicate", SnapshotQuality.Inconsistent);

        Evaluate(everythingWrong).Reason.ShouldBe(IneligibleReason.NotCompleted);
        Evaluate(everythingWrong with { CompletedAt = Completed }).Reason.ShouldBe(IneligibleReason.NoHistory);
        Evaluate(everythingWrong with { CompletedAt = Completed, HasTimeline = true }).Reason.ShouldBe(IneligibleReason.NoInWorkTime);
        Evaluate(everythingWrong with { CompletedAt = Completed, HasTimeline = true, ActiveMinutes = 5 }).Reason.ShouldBe(IneligibleReason.BelowMinThreshold);
        Evaluate(everythingWrong with { CompletedAt = Completed, HasTimeline = true, ActiveMinutes = 50 }).Reason.ShouldBe(IneligibleReason.ExcludedResolution);
        Evaluate(everythingWrong with { CompletedAt = Completed, HasTimeline = true, ActiveMinutes = 50, Resolution = "Done" }).Reason.ShouldBe(IneligibleReason.SnapshotInconsistent);
    }

    [Fact]
    public void Evaluate_ZeroThreshold_ZeroMinutesIsStillNoInWorkTime()
        => Evaluate(Valid() with { ActiveMinutes = 0 }, EligibilitySettings.Create(0, [])).ShouldBe((false, IneligibleReason.NoInWorkTime));

    [Fact]
    public void Evaluate_ZeroThreshold_OneMinuteIsEligible()
        => Evaluate(Valid() with { ActiveMinutes = 1 }, EligibilitySettings.Create(0, [])).IsEligible.ShouldBeTrue();
}
