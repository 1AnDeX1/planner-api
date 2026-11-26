using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Issues;

public class EligibilityPolicyTests
{
    private static readonly DateTimeOffset At = new(2026, 3, 4, 15, 0, 0, TimeSpan.Zero);

    private static IssueFacts Facts(
        bool isDone = true,
        DateTimeOffset? completedAt = null,
        int? target = 120,
        string? resolution = "Done",
        SnapshotQuality quality = SnapshotQuality.Reliable)
        => new(isDone, isDone ? completedAt ?? At : completedAt, target, resolution, quality);

    private static (bool IsEligible, IneligibleReason? Reason) Evaluate(IssueFacts facts, EligibilitySettings? settings = null)
        => EligibilityPolicy.Evaluate(facts, settings ?? EligibilitySettings.Default);

    [Fact]
    public void Evaluate_ACompletedIssueWithATarget_IsEligible()
        => Evaluate(Facts()).ShouldBe((true, null));

    [Fact]
    public void Evaluate_NotDone_IsNotCompleted()
        => Evaluate(Facts(isDone: false)).ShouldBe((false, IneligibleReason.NotCompleted));

    [Fact]
    public void Evaluate_DoneWithoutADate_IsNoCompletedAt_NotNotCompleted()
        => Evaluate(Facts() with { CompletedAt = null }).ShouldBe((false, IneligibleReason.NoCompletedAt));

    [Fact]
    public void Evaluate_NoTarget_IsNoTarget()
        => Evaluate(Facts(target: null)).ShouldBe((false, IneligibleReason.NoTarget));

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void Evaluate_TheThresholdIsOnTheTarget_WhateverItsSource(int target, bool eligible)
        => Evaluate(Facts(target: target)).IsEligible.ShouldBe(eligible);

    [Fact]
    public void Evaluate_BelowTheThreshold_GivesTheReason()
        => Evaluate(Facts(target: 5)).ShouldBe((false, IneligibleReason.BelowMinThreshold));

    [Fact]
    public void Evaluate_ZeroThreshold_AllowsAnyTargetAboveZero()
        => Evaluate(Facts(target: 1), EligibilitySettings.Create(0, [])).IsEligible.ShouldBeTrue();

    [Theory]
    [InlineData("Won't Fix")]
    [InlineData("  won't fix ")]
    [InlineData("DUPLICATE")]
    public void Evaluate_ExcludedResolution_IsIgnoringCaseAndSpaces(string resolution)
        => Evaluate(Facts(resolution: resolution)).ShouldBe((false, IneligibleReason.ExcludedResolution));

    [Fact]
    public void Evaluate_InconsistentSnapshot_IsNotEligible()
        => Evaluate(Facts(quality: SnapshotQuality.Inconsistent)).ShouldBe((false, IneligibleReason.SnapshotInconsistent));

    [Fact]
    public void Evaluate_UnknownSnapshotQuality_StillEligible()
        => Evaluate(Facts(quality: SnapshotQuality.Unknown)).IsEligible.ShouldBeTrue();

    [Fact]
    public void Evaluate_SeveralViolations_TheFirstInTheOrderWins()
    {
        // not done > no date > no target > below threshold > resolution > snapshot
        Evaluate(Facts(isDone: false, target: null, resolution: "Duplicate")).Reason.ShouldBe(IneligibleReason.NotCompleted);
        Evaluate(Facts(target: null, resolution: "Duplicate") with { CompletedAt = null }).Reason.ShouldBe(IneligibleReason.NoCompletedAt);
        Evaluate(Facts(target: null, resolution: "Duplicate")).Reason.ShouldBe(IneligibleReason.NoTarget);
        Evaluate(Facts(target: 3, resolution: "Duplicate")).Reason.ShouldBe(IneligibleReason.BelowMinThreshold);
        Evaluate(Facts(resolution: "Duplicate", quality: SnapshotQuality.Inconsistent)).Reason.ShouldBe(IneligibleReason.ExcludedResolution);
    }
}
