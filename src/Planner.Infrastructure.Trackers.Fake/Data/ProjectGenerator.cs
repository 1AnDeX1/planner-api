using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// Generates the issues of one demo project from its own PCG32 stream (model of plan 05, reworked by plan 13: there are no statuses to
/// walk through any more). Every issue draws the same fixed set of random numbers in the same order whatever its category, so that changing
/// the make-up of a project does not shift the numbers of the other issues. Times are whole minutes in UTC.
/// The generator first draws a hidden "real effort" of the issue (from its type, theme and complexity, as before); a logged time is that effort
/// itself, an estimate is that effort distorted by a planning error and rounded to a quarter of an hour, so the estimates are usually lower.
/// </summary>
internal sealed class ProjectGenerator
{
    private const int DayMinutes = 24 * 60;
    private const int MaxReviewMinutes = 2 * DayMinutes;
    private const int MinReviewMinutes = 30;
    private const string DefaultResolution = "Done";

    // Calendar minutes that a working minute of effort takes: five working days of nine hours in a seven-day week.
    private const double CalendarPerWorkingMinute = 3.7;

    private static readonly double[] TypeWeights = [0.30, 0.50, 0.20];
    private static readonly double[] ComplexityWeights = [8, 14, 18, 18, 14, 10, 8, 5, 3, 2];
    private static readonly double[] PriorityWeights = [0.25, 0.55, 0.20];
    private static readonly string[] Priorities = ["Low", "Medium", "High"];
    private static readonly double[] TypeIntercept = [1.0, 1.9, 1.4];
    private static readonly decimal[] PointsOfComplexity = [1, 1, 2, 2, 3, 3, 5, 5, 8, 13];
    private static readonly decimal[] PointScale = [1, 2, 3, 5, 8, 13];

    private readonly FakeProjectSpec _spec;
    private readonly Pcg32 _rng;
    private readonly double[] _themeEffect = new double[Themes.All.Count];

    public ProjectGenerator(FakeProjectSpec spec)
    {
        _spec = spec;
        _rng = new Pcg32(FakeDatasetSpec.Seed, spec.Stream);
    }

    public (IReadOnlyList<TrackerIssue> Issues, IReadOnlyList<FakeIssueTruth> Truth) Generate()
    {
        for (var i = 0; i < _themeEffect.Length; i++)
        {
            _themeEffect[i] = 0.55 * _rng.NextNormal();
        }

        var plans = BuildPlans();
        _rng.Shuffle(plans);

        var drafts = new List<(TrackerIssue Issue, FakeIssueTruth Truth)>(plans.Count);
        foreach (var plan in plans)
        {
            drafts.Add(BuildIssue(plan));
        }

        // Numbers follow the order of creation (the sort is stable, ties keep the order of generation).
        var numbered = drafts.Select((draft, index) => (draft, index))
            .OrderBy(entry => entry.draft.Issue.CreatedAt)
            .ThenBy(entry => entry.index)
            .Select((entry, position) =>
            {
                var number = position + 1;
                var key = $"{_spec.Key}-{number.ToString(CultureInfo.InvariantCulture)}";
                return (
                    Issue: entry.draft.Issue with { ExternalId = (10000 + number).ToString(CultureInfo.InvariantCulture), Key = key },
                    Truth: entry.draft.Truth with { Key = key });
            })
            .ToList();

        return (numbered.Select(entry => entry.Issue).ToList(), numbered.Select(entry => entry.Truth).ToList());
    }

    // ---- What to generate

    /// <summary>What an issue carries for its target time (the groups of plan 13).</summary>
    private enum Carries
    {
        /// <summary>A logged time and an estimate.</summary>
        WorklogAndEstimate,

        /// <summary>A logged time only.</summary>
        WorklogOnly,

        /// <summary>A logged time; an estimate by chance (70 %).</summary>
        WorklogEstimateByDraw,

        /// <summary>An estimate only: no worklog.</summary>
        EstimateOnly,

        /// <summary>Neither.</summary>
        Nothing,

        /// <summary>Not completed: an estimate by chance (70 %), never a worklog.</summary>
        OpenByDraw,
    }

    private sealed record IssuePlan(FakeIssueCategory Category, string Resolution, Carries Carries, bool OpenInProgress);

    private List<IssuePlan> BuildPlans()
    {
        var plans = new List<IssuePlan>(_spec.Completed + _spec.Open);

        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Eligible, DefaultResolution, Carries.WorklogAndEstimate, false), _spec.WorklogWithEstimate));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Eligible, DefaultResolution, Carries.WorklogOnly, false), _spec.WorklogOnly));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Eligible, DefaultResolution, Carries.EstimateOnly, false), _spec.EstimateOnly));

        foreach (var excluded in _spec.Excluded)
        {
            plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.ExcludedResolution, excluded.Resolution, Carries.WorklogEstimateByDraw, false), excluded.Count));
        }

        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.BelowMinThreshold, DefaultResolution, Carries.WorklogEstimateByDraw, false), _spec.BelowMinThreshold - _spec.BelowMinEstimateOnly));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.BelowMinThreshold, DefaultResolution, Carries.EstimateOnly, false), _spec.BelowMinEstimateOnly));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.NoTarget, DefaultResolution, Carries.Nothing, false), _spec.NoTarget));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.SnapshotInconsistent, DefaultResolution, Carries.WorklogEstimateByDraw, false), _spec.SnapshotInconsistent));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Open, null!, Carries.OpenByDraw, true), _spec.OpenInProgress));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Open, null!, Carries.OpenByDraw, false), _spec.OpenToDo));
        return plans;
    }

    // ---- One issue

    private (TrackerIssue Issue, FakeIssueTruth Truth) BuildIssue(IssuePlan plan)
    {
        // The draws, in a fixed order.
        var kind = (IssueKind)_rng.Choose(TypeWeights);
        var themeIndex = _rng.NextInt(Themes.All.Count);
        var complexity = _rng.Choose(ComplexityWeights) + 1;
        var pointsMissingDraw = _rng.NextDouble();
        var pointsChangeDraw = _rng.NextDouble();
        var ukrainianDraw = _rng.NextDouble();
        var epsilon = _rng.NextNormal();
        var position = _rng.NextDouble();
        var estimateDraw = _rng.NextDouble();
        var estimateNoise = _rng.NextNormal();
        var belowMinMinutes = 1 + _rng.NextInt(9);
        var text = DrawText();
        var priority = Priorities[_rng.Choose(PriorityWeights)];
        var qualityDraw = _rng.NextDouble();
        var updatedExtraMinutes = _rng.NextInt(121);
        var path = DrawPath();
        var people = DrawPeople();
        var openDraw = _rng.NextDouble();

        var theme = Themes.All[themeIndex];
        var ukrainian = ukrainianDraw < 0.30;

        // The hidden real effort: ln(hours) = alpha(type) + 0.45 ln(complexity) + theta(theme) + drift + epsilon.
        var drift = (-0.30 * position) + (position > 0.6 ? 0.25 : 0.0);
        var logHours = TypeIntercept[(int)kind] + (0.45 * Math.Log(complexity)) + _themeEffect[themeIndex] + drift + (0.60 * epsilon);
        var effort = plan.Category == FakeIssueCategory.BelowMinThreshold
            ? belowMinMinutes
            : Math.Max(20, (int)Math.Round(60.0 * Math.Exp(logHours), MidpointRounding.AwayFromZero));

        // What the issue carries: a logged time is the effort itself, an estimate is the effort with a planning error (usually lower).
        var plannedEstimate = Math.Max(15, (int)Math.Round(effort * Math.Exp(-0.25 + (0.4 * estimateNoise)) / 15.0, MidpointRounding.AwayFromZero) * 15);
        var withEstimate = estimateDraw < 0.70;
        int? timeSpent = plan.Carries switch
        {
            Carries.WorklogAndEstimate or Carries.WorklogOnly or Carries.WorklogEstimateByDraw => effort,
            _ => null,
        };
        int? estimate = plan.Carries switch
        {
            Carries.WorklogAndEstimate => plannedEstimate,
            Carries.WorklogOnly or Carries.Nothing => null,
            Carries.EstimateOnly => plan.Category == FakeIssueCategory.BelowMinThreshold ? effort : plannedEstimate,
            _ => withEstimate ? plannedEstimate : null,
        };

        // The calendar: the issue is completed at a place of the window, and was created a "lead time" before (a gap, the work, a review).
        var completed = plan.Category != FakeIssueCategory.Open;
        var windowMinutes = (int)(FakeDatasetSpec.AnchorDate - FakeDatasetSpec.WindowStart).TotalMinutes;
        var completion = FakeDatasetSpec.WindowStart.AddMinutes((int)Math.Floor(position * windowMinutes));
        var lead = plan.Category == FakeIssueCategory.NoTarget
            ? path.GapMinutes
            : path.GapMinutes + (int)Math.Round(effort * CalendarPerWorkingMinute, MidpointRounding.AwayFromZero) + path.ReviewMinutes;

        DateTimeOffset created;
        DateTimeOffset? assignedAt;
        if (completed)
        {
            created = completion.AddMinutes(-lead);
            assignedAt = plan.Category == FakeIssueCategory.NoTarget ? null : created.AddMinutes((int)(lead * 0.25));
        }
        else if (plan.OpenInProgress)
        {
            var start = FakeDatasetSpec.AnchorDate.AddDays(-30).AddMinutes((int)Math.Floor(openDraw * 29 * DayMinutes));
            assignedAt = start;
            created = start.AddMinutes(-path.GapMinutes);
        }
        else
        {
            assignedAt = null;
            created = FakeDatasetSpec.AnchorDate.AddMinutes(-DayMinutes - (int)Math.Floor(openDraw * 39 * DayMinutes));
        }

        // Story points: present at creation, or set later (a third of the issues that had none), or never; one that moves to the next of the scale.
        decimal? initialPoints = pointsMissingDraw < 0.15 ? null : PointsOfComplexity[complexity - 1];
        var pointsChange = initialPoints is not null && pointsChangeDraw < 0.05 && assignedAt is not null;
        var pointsSetLater = initialPoints is null && pointsChangeDraw < 0.33 && assignedAt is not null;
        decimal? currentPoints = pointsChange ? NextOnScale(initialPoints!.Value) : pointsSetLater ? PointsOfComplexity[complexity - 1] : initialPoints;
        var storyPointsOrigin = initialPoints is not null ? StoryPointsOrigin.Creation : pointsSetLater ? StoryPointsOrigin.FirstSet : StoryPointsOrigin.None;

        var changes = new List<TrackerChange>();
        DateTimeOffset? reassignment = null;
        if (assignedAt is { } assigned)
        {
            changes.Add(new TrackerChange(Utc(assigned), "assignee", TrackerFields.Assignee, null, null, people.Assignee, null, people.Assignee));
            if (pointsChange || pointsSetLater)
            {
                changes.Add(new TrackerChange(
                    Utc(assigned), "storyPoints", TrackerFields.StoryPoints, null, Format(initialPoints), null, Format(currentPoints), people.Assignee));
            }

            // The reassignment happens strictly between the assignment and the completion.
            var end = completed ? completion : FakeDatasetSpec.AnchorDate;
            var span = (int)(end - assigned).TotalMinutes;
            if (people.Reassigned && span >= 2)
            {
                reassignment = assigned.AddMinutes(1 + (int)(people.ReassignFraction * (span - 1)));
                changes.Add(new TrackerChange(Utc(reassignment.Value), "assignee", TrackerFields.Assignee, people.Assignee, null, people.NewAssignee, null, people.Reviewer));
            }
        }

        changes = [.. changes.OrderBy(change => change.At)];

        var lastAt = changes.Count > 0 ? changes[^1].At : Utc(created);
        if (completed && Utc(completion) > lastAt)
        {
            lastAt = Utc(completion);
        }

        var updatedAt = Min(lastAt.AddMinutes(updatedExtraMinutes), FakeDatasetSpec.AnchorDate.AddMinutes(-1));

        var terms = ukrainian ? theme.UkrainianTerms : theme.EnglishTerms;
        var (summary, description) = text.Render(kind, theme, terms, ukrainian, themeIndex);
        IReadOnlyList<string> components = [theme.Name];
        IReadOnlyList<string> labels = [.. text.LabelOrder.Take(text.LabelCount).Select(index => theme.Labels[index])];

        var quality = plan.Category == FakeIssueCategory.SnapshotInconsistent
            ? SnapshotQuality.Inconsistent
            : qualityDraw < 0.90 ? SnapshotQuality.Reliable
            : qualityDraw < 0.98 ? SnapshotQuality.Reconstructed
            : SnapshotQuality.Unknown;

        var issue = new TrackerIssue(
            ExternalId: string.Empty,
            Key: string.Empty,
            IssueType: kind.ToString(),
            Priority: priority,
            ParentKey: null,
            Summary: summary,
            DescriptionPlain: description,
            Components: components,
            Labels: labels,
            CreatedAt: Utc(created),
            UpdatedAt: updatedAt,
            IsDone: completed,
            CompletedAt: completed ? Utc(completion) : null,
            CompletionBeforeCreated: false,
            Resolution: completed ? plan.Resolution : null,
            OriginalEstimateMinutes: estimate,
            TimeSpentMinutes: timeSpent,
            StoryPoints: currentPoints,
            Snapshot: new CreationSnapshot(kind.ToString(), components, labels, summary, description),
            SnapshotQuality: quality,
            InitialAssigneeId: null,
            InitialStoryPoints: initialPoints,
            BotAccountIds: [FakeDatasetSpec.BotAccountId],
            Changes: changes);

        // The truth is the same chain the system applies, here applied by the generator on the numbers it wrote.
        var target = TargetTimeResolver.Resolve(timeSpent, estimate);
        var truth = new FakeIssueTruth(string.Empty, plan.Category, target?.Minutes, target?.Source, storyPointsOrigin, theme.Name, complexity);
        return (issue, truth);
    }

    // ---- Texts

    private sealed record TextDraws(
        int SummaryTemplate,
        int ExtraTerm,
        int SentenceCount,
        int[] SentenceTemplates,
        int[] SentenceTerms,
        int NoiseThemeOffset,
        int NoiseTerm,
        int NoiseSentence,
        int[] LabelOrder,
        int LabelCount)
    {
        /// <summary>The summary and the description. The summary always holds the two anchor terms of the theme, one more term and one generic word.</summary>
        public (string Summary, string Description) Render(IssueKind kind, Theme theme, IReadOnlyList<string> terms, bool ukrainian, int themeIndex)
        {
            var a = terms[0];
            var b = terms[1];
            var summary = Themes.FillSummary(Themes.SummaryTemplates(kind, ukrainian)[SummaryTemplate], a, b, terms[2 + ExtraTerm]);

            var templates = Themes.DescriptionTemplates(ukrainian);
            var other = Themes.All[(themeIndex + 1 + NoiseThemeOffset) % Themes.All.Count];
            var noise = (ukrainian ? other.UkrainianTerms : other.EnglishTerms)[NoiseTerm];

            var sentences = new List<string>(SentenceCount);
            for (var i = 0; i < SentenceCount; i++)
            {
                var sentence = Themes.FillDescription(templates[SentenceTemplates[i] % templates.Count], a, b, terms[2 + SentenceTerms[i]]);
                if (i == NoiseSentence % SentenceCount)
                {
                    // One word of another theme as noise, kept inside the sentence.
                    sentence = sentence[..^1] + (ukrainian ? $" (також {noise})." : $" (see {noise}).");
                }

                sentences.Add(sentence);
            }

            return (summary, string.Join(' ', sentences));
        }
    }

    private TextDraws DrawText()
    {
        var summaryTemplate = _rng.NextInt(3);
        var extraTerm = _rng.NextInt(6);
        var sentenceCount = 1 + _rng.NextInt(3);
        var sentenceTemplates = new[] { _rng.NextInt(4), _rng.NextInt(4), _rng.NextInt(4) };
        var sentenceTerms = new[] { _rng.NextInt(6), _rng.NextInt(6), _rng.NextInt(6) };
        var noiseThemeOffset = _rng.NextInt(Themes.All.Count - 1);
        var noiseTerm = _rng.NextInt(8);
        var noiseSentence = _rng.NextInt(3);
        var labelOrder = new List<int> { 0, 1, 2 };
        _rng.Shuffle(labelOrder);
        var labelCount = 1 + _rng.NextInt(3);

        return new TextDraws(
            summaryTemplate, extraTerm, sentenceCount, sentenceTemplates, sentenceTerms,
            noiseThemeOffset, noiseTerm, noiseSentence, [.. labelOrder], labelCount);
    }

    // ---- The durations of an issue's life

    /// <summary>The random durations of an issue's life; the generator uses two of them (the gap before the work and the review after it).</summary>
    private sealed record PathDraws(
        double GapDays,
        double SplitDraw,
        double SplitRatio,
        double BlockDays,
        int ReviewMinutes,
        double QaDraw,
        int QaMinutes,
        double ReopenGapDays,
        double ReopenRatio,
        int ReopenReviewMinutes)
    {
        public int GapMinutes => (int)Math.Round(GapDays * DayMinutes, MidpointRounding.AwayFromZero);
    }

    // All ten numbers are drawn, used or not: the numbers of the issues that follow do not depend on which ones an issue needs.
    private PathDraws DrawPath()
        => new(
            GapDays: 0.5 + (9.5 * _rng.NextDouble()),
            SplitDraw: _rng.NextDouble(),
            SplitRatio: 0.3 + (0.4 * _rng.NextDouble()),
            BlockDays: 0.5 + (2.5 * _rng.NextDouble()),
            ReviewMinutes: MinReviewMinutes + _rng.NextInt(MaxReviewMinutes - MinReviewMinutes + 1),
            QaDraw: _rng.NextDouble(),
            QaMinutes: MinReviewMinutes + _rng.NextInt(MaxReviewMinutes - MinReviewMinutes + 1),
            ReopenGapDays: 0.5 + (4.5 * _rng.NextDouble()),
            ReopenRatio: 0.10 + (0.30 * _rng.NextDouble()),
            ReopenReviewMinutes: MinReviewMinutes + _rng.NextInt(MaxReviewMinutes - MinReviewMinutes + 1));

    private sealed record PeopleDraws(string Assignee, bool Reassigned, string NewAssignee, double ReassignFraction, string Reviewer, bool BotReviews);

    private PeopleDraws DrawPeople()
    {
        var accounts = FakeDatasetSpec.AccountIds;
        var assigneeIndex = _rng.NextInt(accounts.Count);
        var reassigned = _rng.NextDouble() < 0.10;
        var otherDraw = _rng.NextInt(accounts.Count - 1);
        var fraction = _rng.NextDouble();
        var reviewer = accounts[_rng.NextInt(accounts.Count)];
        var bot = _rng.NextDouble() < 0.20;

        // The new assignee is any account except the current one.
        var otherIndex = otherDraw >= assigneeIndex ? otherDraw + 1 : otherDraw;
        return new PeopleDraws(accounts[assigneeIndex], reassigned, accounts[otherIndex], fraction, reviewer, bot);
    }

    // ---- Helpers

    private static decimal NextOnScale(decimal points)
    {
        var index = Array.IndexOf(PointScale, points);
        return index + 1 < PointScale.Length ? PointScale[index + 1] : PointScale[index - 1];
    }

    private static string? Format(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
