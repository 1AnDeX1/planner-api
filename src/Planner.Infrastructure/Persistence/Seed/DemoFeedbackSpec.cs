using Planner.Application.Features.Analytics;

namespace Planner.Infrastructure.Persistence.Seed;

/// <summary>A calendar month in UTC.</summary>
public readonly record struct DemoMonth(int Year, int Month)
{
    public static DemoMonth Of(DateTimeOffset moment)
    {
        var utc = moment.ToUniversalTime();
        return new DemoMonth(utc.Year, utc.Month);
    }

    /// <summary>The first instant of the month.</summary>
    public DateTimeOffset Start => new(Year, Month, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The first instant of the next month (the end of this one, exclusive).</summary>
    public DateTimeOffset End => Start.AddMonths(1);

    public DemoMonth AddMonths(int months)
    {
        var index = (Year * 12) + (Month - 1) + months;
        return new DemoMonth(index / 12, (index % 12) + 1);
    }

    public override string ToString() => $"{Year:D4}-{Month:D2}";
}

/// <summary>An author of the demo forecasts: the team lead and the developer of the demo seed, then invented ones.</summary>
public sealed record DemoAuthor(int Index, string Email, string DisplayName)
{
    /// <summary>The account of the demo tracker this author "is": <c>acc-1</c> for the first, <c>acc-2</c> for the second, and so on.</summary>
    public string AccountId => DemoFeedbackSpec.AccountId(Index);
}

/// <summary>
/// What the feedback seed will make: how many forecasts each author makes in each of six months. Built from the size of a group
/// (<c>max(3, kMinGroup)</c>, never a number of its own) so that the page "can I trust it" shows what it is meant to show: shown months,
/// one month with too few forecasts (<see cref="LowDataMonth"/>) and one month with too few authors (<see cref="HiddenMonth"/>).
/// </summary>
public sealed class DemoFeedbackPlan
{
    private readonly int[][] _counts;

    internal DemoFeedbackPlan(int groupSize, IReadOnlyList<DemoMonth> months, int[][] counts, int hiddenMonth, int? lowDataMonth)
    {
        GroupSize = groupSize;
        Months = months;
        _counts = counts;
        HiddenMonth = hiddenMonth;
        LowDataMonth = lowDataMonth;
    }

    /// <summary>The fewest different authors behind a month that the page shows (<see cref="AnalyticsRules.GroupSize"/>).</summary>
    public int GroupSize { get; }

    /// <summary>The team lead, the developer and one invented author for each member of a group, so that a month can be shown and another hidden.</summary>
    public int AuthorCount => GroupSize + 2;

    /// <summary>The six months, oldest first.</summary>
    public IReadOnlyList<DemoMonth> Months { get; }

    /// <summary>The index of the month with one author fewer than a group needs: the page hides it.</summary>
    public int HiddenMonth { get; }

    /// <summary>
    /// The index of the month with just enough authors and fewer forecasts than <see cref="AnalyticsRules.MinSamples"/> (shown, "low data");
    /// null when that cannot be: a group of that size already has that many forecasts.
    /// </summary>
    public int? LowDataMonth { get; }

    public int Count(int month, int author) => _counts[month][author];

    public int AuthorsIn(int month) => _counts[month].Count(count => count > 0);

    public int ForecastsIn(int month) => _counts[month].Sum();

    public int ForecastsBy(int author) => _counts.Sum(row => row[author]);

    public int Total => _counts.Sum(row => row.Sum());

    /// <summary>The months the page shows (enough authors).</summary>
    public IEnumerable<int> ShownMonths => Enumerable.Range(0, Months.Count).Where(month => month != HiddenMonth);
}

/// <summary>
/// The specification of the feedback seed (plan 12, 12.4): data, not code. The matrix below is the one of the plan for a group of three;
/// for a larger group more invented authors join in the same pattern.
/// </summary>
public static class DemoFeedbackSpec
{
    public const int MonthCount = 6;

    /// <summary>The invented authors the seed can use; with the team lead and the developer that makes the most authors one project can have here.</summary>
    public static readonly IReadOnlyList<(string DisplayName, string Email)> GhostAuthors =
    [
        ("Kateryna Vovk", "kateryna.vovk@demo.local"),
        ("Oleksandr Hnatiuk", "oleksandr.hnatiuk@demo.local"),
        ("Nadiia Pavlenko", "nadiia.pavlenko@demo.local"),
        ("Yurii Koval", "yurii.koval@demo.local"),
        ("Halyna Boiko", "halyna.boiko@demo.local"),
        ("Roman Tymoshenko", "roman.tymoshenko@demo.local"),
        ("Viktoriia Sydorenko", "viktoriia.sydorenko@demo.local"),
        ("Bohdan Marchenko", "bohdan.marchenko@demo.local"),
    ];

    /// <summary>The most authors one demo project is given: the team lead, the developer and the invented ones.</summary>
    public const int MaxAuthors = 8;

    /// <summary>The largest group the plan can be built for: every group needs two authors more than its size (a month shown, a month hidden).</summary>
    public const int MaxGroupSize = MaxAuthors - 2;

    // The months that are shown in full (the first three and the last), oldest first.
    private static readonly int[] ShownSlots = [0, 1, 2, 5];

    // The team lead's forecasts in those months.
    private static readonly int[] LeadInShown = [3, 2, 3, 3];

    // The invented authors' forecasts in those months, for the first three of them; further ones repeat the pattern.
    // Plan 13: only an issue with a worklog gives a fact, so there are fewer candidates per month (the newest month of DEMO has 17); the last month asks for no more than that allows for a group of five.
    private static readonly int[][] GhostInShown = [[2, 1, 1], [2, 2, 2], [2, 2, 2], [2, 2, 2]];

    /// <summary>The account of the demo tracker of the author with this index (0 is the team lead).</summary>
    public static string AccountId(int authorIndex) => $"acc-{authorIndex + 1}";

    /// <param name="groupSize"><c>AnalyticsRules.GroupSize(kMinGroup)</c> of the project.</param>
    /// <param name="lastMonth">The month of the newest issue of the project; the plan covers it and the five months before.</param>
    public static DemoFeedbackPlan Build(int groupSize, DemoMonth lastMonth)
    {
        if (groupSize < AnalyticsRules.MinGroupFloor)
        {
            throw new InvalidOperationException($"The size of a group cannot be below {AnalyticsRules.MinGroupFloor}; got {groupSize}.");
        }

        if (groupSize > MaxGroupSize)
        {
            throw new InvalidOperationException(
                $"The demo feedback needs {groupSize + 2} authors for a group of {groupSize} (kMinGroup of the project is too high) and the seed makes at most {MaxAuthors}. "
                + "Lower kMinGroup of the project or leave Seed:DemoFeedback off.");
        }

        var authors = groupSize + 2;
        var counts = new int[MonthCount][];
        for (var month = 0; month < MonthCount; month++)
        {
            counts[month] = new int[authors];
        }

        var hidden = MonthCount - 2;
        var lowData = MonthCount - 3;

        for (var slot = 0; slot < ShownSlots.Length; slot++)
        {
            counts[ShownSlots[slot]][0] = LeadInShown[slot];
            for (var ghost = 0; ghost < groupSize; ghost++)
            {
                counts[ShownSlots[slot]][2 + ghost] = GhostInShown[slot][ghost % GhostInShown[slot].Length];
            }
        }

        // The developer makes one forecast less than a profile needs, spread over the shown months: the second state of the profile.
        for (var i = 0; i < AnalyticsRules.MinSamples - 1; i++)
        {
            counts[ShownSlots[i % ShownSlots.Length]][1]++;
        }

        // The month before the last: just enough authors (a group), and as few forecasts as the lead's one or two plus one each.
        counts[lowData][0] = Math.Clamp(AnalyticsRules.MinSamples - 1 - (groupSize - 1), 1, 2);
        for (var ghost = 0; ghost < groupSize - 1; ghost++)
        {
            counts[lowData][2 + ghost] = 1;
        }

        // The month the page hides: one author fewer than a group.
        counts[hidden][0] = 2;
        for (var ghost = 0; ghost < groupSize - 2; ghost++)
        {
            counts[hidden][2 + ghost] = 1;
        }

        var months = new DemoMonth[MonthCount];
        for (var month = 0; month < MonthCount; month++)
        {
            months[month] = lastMonth.AddMonths(month - (MonthCount - 1));
        }

        var plan = new DemoFeedbackPlan(
            groupSize,
            months,
            counts,
            hidden,
            lowDataMonth: counts[lowData].Sum() < AnalyticsRules.MinSamples ? lowData : null);
        EnsureConstraints(plan);
        return plan;
    }

    /// <summary>
    /// C1 to C4 of plan 12: what the page must show. Checked here, when the plan is made, so that a change of a threshold cannot leave the
    /// seed quietly making something else.
    /// </summary>
    private static void EnsureConstraints(DemoFeedbackPlan plan)
    {
        var group = plan.GroupSize;
        var months = plan.Months.Count;

        // C1: one month has one author fewer than a group (hidden); every other has at least a group; the month with too few forecasts
        // (if there can be one) is the month before the hidden one and has exactly a group of authors.
        Require(plan.AuthorsIn(plan.HiddenMonth) == group - 1, "the hidden month must have exactly one author fewer than a group");
        for (var month = 0; month < months; month++)
        {
            if (month != plan.HiddenMonth)
            {
                Require(plan.AuthorsIn(month) >= group, $"month {month} must have at least a group of authors");
                if (month != plan.LowDataMonth)
                {
                    Require(plan.ForecastsIn(month) >= AnalyticsRules.MinSamples, $"month {month} must have at least {AnalyticsRules.MinSamples} forecasts");
                }
            }
        }

        if (plan.LowDataMonth is { } low)
        {
            Require(plan.AuthorsIn(low) == group, "the month with too few forecasts must have exactly a group of authors");
            Require(plan.ForecastsIn(low) < AnalyticsRules.MinSamples, "the month with too few forecasts must have fewer than MinSamples forecasts");
        }

        // C2: the team lead has enough forecasts for the profile, the developer one fewer.
        Require(plan.ForecastsBy(0) >= AnalyticsRules.MinSamples, "the team lead must have at least MinSamples forecasts");
        Require(plan.ForecastsBy(1) == AnalyticsRules.MinSamples - 1, "the developer must have MinSamples - 1 forecasts");

        // C3: enough shown months for the total of the page (it is made of the shown months only) to say something.
        Require(plan.ShownMonths.Count() >= 3, "at least three months must be shown");

        // C4: the hidden month is the one before the last (the window of the page drops the oldest months first), the low-data month the one before it.
        Require(plan.HiddenMonth == months - 2, "the hidden month must be the one before the last");
        Require(plan.LowDataMonth is null || plan.LowDataMonth == months - 3, "the month with too few forecasts must come right before the hidden one");
    }

    private static void Require(bool condition, string rule)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"The demo feedback specification breaks a rule: {rule}.");
        }
    }
}
