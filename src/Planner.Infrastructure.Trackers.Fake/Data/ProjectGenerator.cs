using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// Generates the issues of one demo project from its own PCG32 stream (model of plan 05, "Модель однієї звичайної задачі").
/// Every issue draws the same fixed set of random numbers in the same order whatever its category, so that changing the
/// make-up of a project does not shift the numbers of the other issues. Times are whole minutes in UTC.
/// </summary>
internal sealed class ProjectGenerator
{
    private const int DayMinutes = 24 * 60;
    private const int MaxReviewMinutes = 2 * DayMinutes;
    private const int MinReviewMinutes = 30;
    private const string DefaultResolution = "Done";

    private static readonly double[] TypeWeights = [0.30, 0.50, 0.20];
    private static readonly double[] ComplexityWeights = [8, 14, 18, 18, 14, 10, 8, 5, 3, 2];
    private static readonly double[] PriorityWeights = [0.25, 0.55, 0.20];
    private static readonly string[] Priorities = ["Low", "Medium", "High"];
    private static readonly double[] TypeIntercept = [1.0, 1.9, 1.4];
    private static readonly decimal[] PointsOfComplexity = [1, 1, 2, 2, 3, 3, 5, 5, 8, 13];
    private static readonly decimal[] PointScale = [1, 2, 3, 5, 8, 13];

    private readonly FakeProjectSpec _spec;
    private readonly Pcg32 _rng;
    private readonly WorkClock _clock = new();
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

    private sealed record IssuePlan(FakeIssueCategory Category, string Resolution, bool Reopened, bool Historical, bool OpenInProgress);

    private List<IssuePlan> BuildPlans()
    {
        var plans = new List<IssuePlan>(_spec.Completed + _spec.Open);

        // The reopened and the historical issues are part of the eligible ones and never the same issue.
        for (var i = 0; i < _spec.Eligible; i++)
        {
            var reopened = i < _spec.Reopened;
            var historical = !reopened && i < _spec.Reopened + _spec.HistoricalStatus;
            plans.Add(new IssuePlan(FakeIssueCategory.Eligible, DefaultResolution, reopened, historical, false));
        }

        foreach (var excluded in _spec.Excluded)
        {
            plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.ExcludedResolution, excluded.Resolution, false, false, false), excluded.Count));
        }

        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.BelowMinThreshold, DefaultResolution, false, false, false), _spec.BelowMinThreshold));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.NoInWorkTime, DefaultResolution, false, false, false), _spec.NoInWorkTime));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.SnapshotInconsistent, DefaultResolution, false, false, false), _spec.SnapshotInconsistent));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Open, null!, false, false, true), _spec.OpenInProgress));
        plans.AddRange(Enumerable.Repeat(new IssuePlan(FakeIssueCategory.Open, null!, false, false, false), _spec.OpenToDo));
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

        // Target active time: ln(hours) = alpha(type) + 0.45 ln(complexity) + theta(theme) + drift + epsilon.
        var drift = (-0.30 * position) + (position > 0.6 ? 0.25 : 0.0);
        var logHours = TypeIntercept[(int)kind] + (0.45 * Math.Log(complexity)) + _themeEffect[themeIndex] + drift + (0.60 * epsilon);
        var active = plan.Category == FakeIssueCategory.BelowMinThreshold
            ? belowMinMinutes
            : Math.Max(20, (int)Math.Round(60.0 * Math.Exp(logHours), MidpointRounding.AwayFromZero));

        var schedule = plan.Category switch
        {
            FakeIssueCategory.Open => ScheduleOpen(plan, path, people, openDraw),
            FakeIssueCategory.NoInWorkTime => ScheduleWithoutWork(path, people, position),
            _ => ScheduleCompleted(plan, path, people, active, position),
        };

        var activeTruth = plan.Category switch
        {
            FakeIssueCategory.Open or FakeIssueCategory.NoInWorkTime => 0,
            _ => active + (plan.Reopened ? path.ReopenWorkMinutes(active) : 0),
        };

        // Story points: a missing value, or one that moves to the next one of the scale when work starts.
        decimal? initialPoints = pointsMissingDraw < 0.15 ? null : PointsOfComplexity[complexity - 1];
        var pointsChange = initialPoints is not null && pointsChangeDraw < 0.05 && schedule.WorkStart is not null;
        decimal? currentPoints = pointsChange ? NextOnScale(initialPoints!.Value) : initialPoints;

        var changes = new List<TrackerChange>();
        foreach (var move in schedule.Moves)
        {
            changes.Add(new TrackerChange(Utc(move.At), "status", TrackerFields.Status, move.From.ExternalId, move.From.Name, move.To.ExternalId, move.To.Name, move.Author));
        }

        if (schedule.WorkStart is { } workStart)
        {
            changes.Add(new TrackerChange(Utc(workStart), "assignee", TrackerFields.Assignee, null, null, people.Assignee, null, people.Assignee));
            if (pointsChange)
            {
                changes.Add(new TrackerChange(
                    Utc(workStart), "storyPoints", TrackerFields.StoryPoints, null, Format(initialPoints), null, Format(currentPoints), people.Assignee));
            }
        }

        if (schedule.Reassignment is { } reassignment)
        {
            changes.Add(new TrackerChange(Utc(reassignment), "assignee", TrackerFields.Assignee, people.Assignee, null, people.NewAssignee, null, people.Reviewer));
        }

        changes = [.. changes.OrderBy(change => change.At)];

        var current = changes.LastOrDefault(change => change.Field == TrackerFields.Status)?.ToId is { } currentId
            ? StatusById(currentId)
            : FakeStatuses.ToDo;
        var lastAt = changes.Count > 0 ? changes[^1].At : Utc(schedule.CreatedAt);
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

        int? estimate = estimateDraw < 0.70
            ? Math.Max(15, (int)Math.Round(active * Math.Exp(-0.25 + (0.4 * estimateNoise)) / 15.0, MidpointRounding.AwayFromZero) * 15)
            : null;

        var completed = plan.Category != FakeIssueCategory.Open;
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
            CreatedAt: Utc(schedule.CreatedAt),
            UpdatedAt: updatedAt,
            Resolution: completed ? plan.Resolution : null,
            OriginalEstimateMinutes: estimate,
            TimeSpentMinutes: null,
            StoryPoints: currentPoints,
            CurrentStatus: current,
            CurrentStatusCategory: FakeStatuses.CategoryOf(current),
            Snapshot: new CreationSnapshot(kind.ToString(), components, labels, summary, description),
            SnapshotQuality: quality,
            InitialStatus: FakeStatuses.ToDo,
            InitialAssigneeId: null,
            InitialStoryPoints: initialPoints,
            BotAccountIds: [FakeDatasetSpec.BotAccountId],
            Changes: changes);

        var truth = new FakeIssueTruth(string.Empty, plan.Category, activeTruth, plan.Reopened, plan.Historical, theme.Name, complexity);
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

    // ---- The path through the statuses

    /// <summary>The random durations of an issue's life; used (or not) according to its category.</summary>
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

        public int BlockMinutes => (int)Math.Round(BlockDays * DayMinutes, MidpointRounding.AwayFromZero);

        public int ReopenGapMinutes => (int)Math.Round(ReopenGapDays * DayMinutes, MidpointRounding.AwayFromZero);

        /// <summary>The second stay in work of a reopened issue: 10-40 % of the first one.</summary>
        public int ReopenWorkMinutes(int active) => Math.Max(1, (int)Math.Round(active * ReopenRatio, MidpointRounding.AwayFromZero));

        /// <summary>A quarter of the issues is blocked in the middle of the work: the first stay is a share of the total, the second the rest.</summary>
        public (int First, int Second) Split(int active, bool allowed)
        {
            if (!allowed || SplitDraw >= 0.25 || active < 2)
            {
                return (active, 0);
            }

            var first = Math.Clamp((int)Math.Round(active * SplitRatio, MidpointRounding.AwayFromZero), 1, active - 1);
            return (first, active - first);
        }
    }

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

    private sealed record PeopleDraws(string Assignee, bool Reassigned, string NewAssignee, double ReassignFraction, string Reviewer, bool BotReviews)
    {
        public string QaAuthor => BotReviews ? FakeDatasetSpec.BotAccountId : Reviewer;
    }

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

    private sealed record Move(DateTimeOffset At, TrackerStatusRef From, TrackerStatusRef To, string Author);

    /// <summary>The times of one issue. <c>WorkStart</c> is the first move to <c>In Progress</c> (null when the work never started).</summary>
    private sealed record Schedule(DateTimeOffset CreatedAt, IReadOnlyList<Move> Moves, DateTimeOffset? WorkStart, DateTimeOffset? Reassignment, DateTimeOffset? Completion);

    /// <summary>The whole path of a completed issue for a given start of work; a pure function of its arguments.</summary>
    private Schedule BuildCompletedPath(IssuePlan plan, PathDraws path, PeopleDraws people, int active, DateTimeOffset start)
    {
        var (first, second) = path.Split(active, allowed: plan.Category != FakeIssueCategory.BelowMinThreshold);
        var moves = new List<Move>();
        var previous = FakeStatuses.ToDo;

        void MoveTo(DateTimeOffset at, TrackerStatusRef to, string author)
        {
            moves.Add(new Move(at, previous, to, author));
            previous = to;
        }

        MoveTo(start, FakeStatuses.InProgress, people.Assignee);
        var firstEnd = _clock.AddWorkingMinutes(start, first);

        // The reassignment happens strictly inside the first stay in work.
        DateTimeOffset? reassignment = null;
        var span = (int)(firstEnd - start).TotalMinutes;
        if (people.Reassigned && span >= 2)
        {
            reassignment = start.AddMinutes(1 + (int)(people.ReassignFraction * (span - 1)));
        }

        var holder = reassignment is null ? people.Assignee : people.NewAssignee;
        DateTimeOffset workEnd;
        if (second > 0)
        {
            MoveTo(firstEnd, FakeStatuses.Blocked, holder);
            var resumed = firstEnd.AddMinutes(path.BlockMinutes);
            MoveTo(resumed, FakeStatuses.InProgress, holder);
            workEnd = _clock.AddWorkingMinutes(resumed, second);
        }
        else
        {
            workEnd = firstEnd;
        }

        MoveTo(workEnd, FakeStatuses.CodeReview, holder);
        var next = workEnd.AddMinutes(path.ReviewMinutes);
        var checkStatus = plan.Historical ? FakeStatuses.InTesting : path.QaDraw < 0.5 ? FakeStatuses.Qa : null;
        if (checkStatus is not null)
        {
            MoveTo(next, checkStatus, people.QaAuthor);
            next = next.AddMinutes(path.QaMinutes);
        }

        MoveTo(next, FakeStatuses.Done, people.Reviewer);

        if (plan.Reopened)
        {
            var reopenedAt = next.AddMinutes(path.ReopenGapMinutes);
            MoveTo(reopenedAt, FakeStatuses.InProgress, people.Reviewer);
            var reopenedEnd = _clock.AddWorkingMinutes(reopenedAt, path.ReopenWorkMinutes(active));
            MoveTo(reopenedEnd, FakeStatuses.CodeReview, holder);
            MoveTo(reopenedEnd.AddMinutes(path.ReopenReviewMinutes), FakeStatuses.Done, people.Reviewer);
        }

        return new Schedule(start.AddMinutes(-path.GapMinutes), moves, start, reassignment, moves[^1].At);
    }

    private Schedule ScheduleCompleted(IssuePlan plan, PathDraws path, PeopleDraws people, int active, double position)
    {
        var windowMinutes = (int)(FakeDatasetSpec.AnchorDate - FakeDatasetSpec.WindowStart).TotalMinutes;
        var target = FakeDatasetSpec.WindowStart.AddMinutes((int)Math.Floor(position * windowMinutes));

        // The path takes about the same real time wherever it starts, so measure it once and aim the start so that the work ends at the target.
        var probe = BuildCompletedPath(plan, path, people, active, SnapToWorkingFive(FakeDatasetSpec.WindowStart));
        var length = probe.Completion!.Value - probe.WorkStart!.Value;

        var start = SnapToWorkingFive(target - length);
        var schedule = BuildCompletedPath(plan, path, people, active, start);

        // Completion must fall into the window; the start moves a day at a time (deterministically) until it does.
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            if (schedule.Completion >= FakeDatasetSpec.AnchorDate)
            {
                start = EarlierWorkingStart(start);
            }
            else if (schedule.Completion < FakeDatasetSpec.WindowStart)
            {
                start = SnapToWorkingFive(start.AddDays(1));
            }
            else
            {
                return schedule;
            }

            schedule = BuildCompletedPath(plan, path, people, active, start);
        }

        throw new InvalidOperationException(
            $"The generated path could not be placed in the completion window: {plan.Category}, active {active} min, target {target:O}, start {start:O}, completion {schedule.Completion:O}, length {length}.");
    }

    /// <summary>To Do straight to Done: the issue is closed without any work.</summary>
    private static Schedule ScheduleWithoutWork(PathDraws path, PeopleDraws people, double position)
    {
        var windowMinutes = (int)(FakeDatasetSpec.AnchorDate - FakeDatasetSpec.WindowStart).TotalMinutes;
        var done = FakeDatasetSpec.WindowStart.AddMinutes((int)Math.Floor(position * windowMinutes));
        var moves = new List<Move> { new(done, FakeStatuses.ToDo, FakeStatuses.Done, people.Reviewer) };

        return new Schedule(done.AddMinutes(-path.GapMinutes), moves, null, null, done);
    }

    /// <summary>An issue that is not finished: still in To Do, or in work since some time in the last 30 days.</summary>
    private Schedule ScheduleOpen(IssuePlan plan, PathDraws path, PeopleDraws people, double draw)
    {
        if (!plan.OpenInProgress)
        {
            var created = FakeDatasetSpec.AnchorDate.AddMinutes(-DayMinutes - (int)Math.Floor(draw * 39 * DayMinutes));
            return new Schedule(created, [], null, null, null);
        }

        var start = SnapToWorkingFive(FakeDatasetSpec.AnchorDate.AddDays(-30).AddMinutes((int)Math.Floor(draw * 29 * DayMinutes)));
        var moves = new List<Move> { new(start, FakeStatuses.ToDo, FakeStatuses.InProgress, people.Assignee) };
        return new Schedule(start.AddMinutes(-path.GapMinutes), moves, start, null, null);
    }

    // ---- Helpers

    /// <summary>The first working minute at or after the instant that is a multiple of five (minutes of the hour).</summary>
    private DateTimeOffset SnapToWorkingFive(DateTimeOffset instant)
    {
        const long five = 5 * TimeSpan.TicksPerMinute;
        var ticks = ((instant.UtcTicks + five - 1) / five) * five;
        return _clock.NextWorkingMinute(new DateTimeOffset(ticks, TimeSpan.Zero));
    }

    /// <summary>A start of work at least a day earlier; snapping moves forward, so a day back over a weekend must go further to really move.</summary>
    private DateTimeOffset EarlierWorkingStart(DateTimeOffset start)
    {
        var candidate = start.AddDays(-1);
        while (SnapToWorkingFive(candidate) >= start)
        {
            candidate = candidate.AddDays(-1);
        }

        return SnapToWorkingFive(candidate);
    }

    private static decimal NextOnScale(decimal points)
    {
        var index = Array.IndexOf(PointScale, points);
        return index + 1 < PointScale.Length ? PointScale[index + 1] : PointScale[index - 1];
    }

    private static string? Format(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;

    private static TrackerStatusRef StatusById(string id)
        => new[] { FakeStatuses.ToDo, FakeStatuses.InProgress, FakeStatuses.CodeReview, FakeStatuses.Qa, FakeStatuses.Blocked, FakeStatuses.Done, FakeStatuses.InTesting }
            .Single(status => status.ExternalId == id);
}
