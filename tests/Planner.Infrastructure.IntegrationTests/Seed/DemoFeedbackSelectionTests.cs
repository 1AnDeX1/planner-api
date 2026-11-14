using Planner.Infrastructure.Persistence.Seed;

namespace Planner.Infrastructure.IntegrationTests.Seed;

/// <summary>Plan 12, tests 3 and 4: which issues the seed forecasts is decided by a hash of the key, never by chance.</summary>
public class DemoFeedbackSelectionTests
{
    private static readonly Guid Olena = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Taras = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private static DemoCandidate Candidate(int number, DateTimeOffset createdAt, Guid? person = null, int? estimate = 120)
        => new(
            Guid.NewGuid(),
            $"DEMO-{number}",
            $"Issue {number}",
            null,
            "story",
            [],
            [],
            null,
            estimate,
            createdAt,
            createdAt.AddDays(3),
            person);

    private static readonly DateTimeOffset April = new(2026, 4, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset May = new(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);

    // Test 4: the values must not move (they decide which issues the demo shows).
    [Theory]
    [InlineData("", 2166136261u)]
    [InlineData("a", 3826002220u)]
    [InlineData("foobar", 3214735720u)]
    public void Fnv1a_MatchesTheKnownVectors(string text, uint expected)
        => DemoFeedbackSelection.Fnv1a(text).ShouldBe(expected);

    [Fact]
    public void Fnv1a_OfTheKeysTheSeedHashes_IsFixed()
    {
        DemoFeedbackSelection.Salt.ShouldBe("demo-feedback-v1");
        DemoFeedbackSelection.Fnv1a("DEMO-1" + DemoFeedbackSelection.Salt).ShouldBe(DemoFeedbackSelection.Fnv1a("DEMO-1demo-feedback-v1"));
        DemoFeedbackSelection.Fnv1a("DEMO-1demo-feedback-v1").ShouldBe(Reference("DEMO-1demo-feedback-v1"));
        DemoFeedbackSelection.Fnv1a("DEMO-715demo-feedback-v1").ShouldBe(Reference("DEMO-715demo-feedback-v1"));
    }

    // The textbook definition, written out again here so that the code under test is not its own oracle.
    private static uint Reference(string text)
    {
        ulong hash = 0x811C9DC5;
        foreach (var value in System.Text.Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ value) * 0x01000193 & 0xFFFFFFFF;
        }

        return (uint)hash;
    }

    [Fact]
    public void Order_IsTheSame_WhateverTheOrderOfTheInput()
    {
        var candidates = Enumerable.Range(1, 40).Select(number => Candidate(number, April, number % 3 == 0 ? Olena : Taras)).ToList();

        var forward = DemoFeedbackSelection.Order(candidates, Olena).Select(candidate => candidate.Key).ToArray();
        var backward = DemoFeedbackSelection.Order(Enumerable.Reverse(candidates), Olena).Select(candidate => candidate.Key).ToArray();
        var shuffled = DemoFeedbackSelection.Order(candidates.OrderBy(candidate => DemoFeedbackSelection.Fnv1a(candidate.Key + "x")), Olena).Select(candidate => candidate.Key).ToArray();

        backward.ShouldBe(forward);
        shuffled.ShouldBe(forward);
        forward.Length.ShouldBe(40);
    }

    [Fact]
    public void Order_PutsThePreferredPersonsIssuesFirst_AndEachGroupByHash()
    {
        var candidates = Enumerable.Range(1, 30).Select(number => Candidate(number, April, number % 3 == 0 ? Olena : Taras)).ToList();

        var ordered = DemoFeedbackSelection.Order(candidates, Olena);

        var preferred = candidates.Count(candidate => candidate.PrimaryPersonId == Olena);
        ordered.Take(preferred).ShouldAllBe(candidate => candidate.PrimaryPersonId == Olena);
        ordered.Skip(preferred).ShouldAllBe(candidate => candidate.PrimaryPersonId == Taras);

        var hashes = ordered.Take(preferred).Select(candidate => DemoFeedbackSelection.Fnv1a(candidate.Key + DemoFeedbackSelection.Salt)).ToArray();
        hashes.ShouldBe(hashes.Order().ToArray());
    }

    [Fact]
    public void Order_WithoutAPreferredPerson_IsByHashAlone()
    {
        var candidates = Enumerable.Range(1, 20).Select(number => Candidate(number, April, Olena)).ToList();

        var hashes = DemoFeedbackSelection.Order(candidates, null)
            .Select(candidate => DemoFeedbackSelection.Fnv1a(candidate.Key + DemoFeedbackSelection.Salt)).ToArray();

        hashes.ShouldBe(hashes.Order().ToArray());
    }

    [Fact]
    public void ThePool_GivesEveryIssueOnce_ForTheWholeSeed()
    {
        var candidates = Enumerable.Range(1, 12).Select(number => Candidate(number, April)).ToList();
        var pool = new DemoCandidatePool(candidates);
        var cell = new DemoCell(new DemoMonth(2026, 4), 0);

        var given = Enumerable.Range(0, 12).Select(_ => pool.Next(cell, null).Key).ToArray();

        given.Distinct().Count().ShouldBe(12);
        // Another author in the same month gets nothing that was given.
        Should.Throw<InvalidOperationException>(() => pool.Next(new DemoCell(new DemoMonth(2026, 4), 1), null));
    }

    [Fact]
    public void ThePool_GivesOnlyTheIssuesCreatedInTheMonthOfTheCell()
    {
        var pool = new DemoCandidatePool([Candidate(1, April), Candidate(2, May)]);

        pool.Next(new DemoCell(new DemoMonth(2026, 5), 0), null).Key.ShouldBe("DEMO-2");
        pool.Next(new DemoCell(new DemoMonth(2026, 4), 0), null).Key.ShouldBe("DEMO-1");
    }

    [Fact]
    public void ThePool_PutsThePreferredPersonFirst()
    {
        var candidates = Enumerable.Range(1, 20).Select(number => Candidate(number, April, number == 17 ? Olena : Taras)).ToList();
        var pool = new DemoCandidatePool(candidates);

        pool.Next(new DemoCell(new DemoMonth(2026, 4), 0), Olena).Key.ShouldBe("DEMO-17");
    }

    [Fact]
    public void ThePool_SkipsTheKeysAnEarlierRunUsed()
    {
        var candidates = Enumerable.Range(1, 6).Select(number => Candidate(number, April)).ToList();
        var first = new DemoCandidatePool(candidates);
        var cell = new DemoCell(new DemoMonth(2026, 4), 0);
        var firstTwo = new[] { first.Next(cell, null).Key, first.Next(cell, null).Key };

        var second = new DemoCandidatePool(candidates, firstTwo);

        var rest = Enumerable.Range(0, 4).Select(_ => second.Next(cell, null).Key).ToArray();
        rest.ShouldNotContain(firstTwo[0]);
        rest.ShouldNotContain(firstTwo[1]);
        Should.Throw<InvalidOperationException>(() => second.Next(cell, null));
    }

    [Fact]
    public void ThePool_WithTooFewIssues_FailsNamingTheCell()
    {
        var pool = new DemoCandidatePool([Candidate(1, April)]);
        pool.Next(new DemoCell(new DemoMonth(2026, 4), 0), null);

        var thrown = Should.Throw<InvalidOperationException>(() => pool.Next(new DemoCell(new DemoMonth(2026, 4), 2), null));

        thrown.Message.ShouldContain("2026-04");
        thrown.Message.ShouldContain("author 3");
    }

    [Fact]
    public void EstimateFor_LeavesAboutEveryFourthIssueWithoutOne_AndNeverMakesOneUp()
    {
        var candidates = Enumerable.Range(1, 400).Select(number => Candidate(number, April)).ToList();

        var without = candidates.Count(candidate => DemoFeedbackSelection.EstimateFor(candidate) is null);

        without.ShouldBeInRange(60, 140);
        candidates.Where(candidate => DemoFeedbackSelection.EstimateFor(candidate) is not null)
            .ShouldAllBe(candidate => DemoFeedbackSelection.EstimateFor(candidate) == candidate.EstimateMinutes);
        DemoFeedbackSelection.EstimateFor(Candidate(1, April, estimate: null)).ShouldBeNull();
        DemoFeedbackSelection.EstimateFor(Candidate(1, April, estimate: 0)).ShouldBeNull();
    }

    [Fact]
    public void LinkDelay_IsBetweenOneAndSeventyTwoHours_AndTheSameEveryTime()
    {
        foreach (var number in Enumerable.Range(1, 200))
        {
            var candidate = Candidate(number, April);

            var delay = DemoFeedbackSelection.LinkDelay(candidate);

            delay.ShouldBeInRange(TimeSpan.FromHours(1), TimeSpan.FromHours(72));
            delay.ShouldBe(DemoFeedbackSelection.LinkDelay(candidate));
        }
    }
}
