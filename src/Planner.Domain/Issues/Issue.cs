using Planner.Domain.Common;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>
/// An issue of a project with its timeline of statuses, the "at creation" snapshot used for similarity and the values derived
/// from them (completion time, active time, eligibility). The derived values are never set from outside: they are
/// computed by <see cref="Recalculate"/> from the timeline, which is the single source of truth (not the tracker's resolution date).
/// Invariants (also CHECK constraints of the table): an eligible issue has a completion time and active minutes,
/// a non-eligible one has a reason, active minutes are not negative.
/// </summary>
public sealed class Issue : AggregateRoot
{
    private readonly List<StatusInterval> _intervals = [];

    /// <summary>For ORM materialization only.</summary>
    private Issue()
    {
    }

    private Issue(Guid id, Guid projectId, IssueCurrentState state, DateTimeOffset now) : base(id)
    {
        ProjectId = projectId;
        ExternalId = state.ExternalId;
        CreatedAt = state.CreatedAt.ToUniversalTime();
        Apply(state, now);

        IsEligible = false;
        IneligibleReason = Issues.IneligibleReason.NotCompleted;
    }

    public Guid ProjectId { get; private set; }

    /// <summary>The stable id in the tracker.</summary>
    public string ExternalId { get; private set; } = string.Empty;

    /// <summary>The key shown to people (<c>SCRUM-123</c>); changes when the issue is moved.</summary>
    public string ExternalKey { get; private set; } = string.Empty;

    public string IssueType { get; private set; } = string.Empty;

    public string? Priority { get; private set; }

    public string? ParentExternalKey { get; private set; }

    /// <summary>The current summary (for display).</summary>
    public string Summary { get; private set; } = string.Empty;

    /// <summary>The current description as plain text (for display).</summary>
    public string Description { get; private set; } = string.Empty;

    public IReadOnlyList<string> Components { get; private set; } = [];

    public IReadOnlyList<string> Labels { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The start of the closing run of "done" intervals; null while the issue is not completed.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    public string? Resolution { get; private set; }

    public Guid? FinalStatusId { get; private set; }

    /// <summary>A person's own estimate, for the plan/fact view.</summary>
    public int? OriginalEstimateMinutes { get; private set; }

    /// <summary>The current story points.</summary>
    public decimal? StoryPoints { get; private set; }

    public int? TimeSpentMinutes { get; private set; }

    /// <summary>The person who held the issue in work the longest. Never exposed with analogs.</summary>
    public Guid? PrimaryPersonId { get; private set; }

    /// <summary>The target variable: working minutes in "in work" statuses. Null until the first <see cref="Recalculate"/>.</summary>
    public int? ActiveMinutes { get; private set; }

    public int? Episodes { get; private set; }

    public bool Reopened { get; private set; }

    /// <summary>The <c>mapping_version</c> of the project the active time was computed with.</summary>
    public int? ActiveTimeMappingVersion { get; private set; }

    public bool IsEligible { get; private set; }

    public IneligibleReason? IneligibleReason { get; private set; }

    public SnapshotQuality SnapshotQuality { get; private set; }

    public bool DeletedInTracker { get; private set; }

    public DateTimeOffset ExternalUpdatedAt { get; private set; }

    public DateTimeOffset LastSyncedAt { get; private set; }

    public string Url { get; private set; } = string.Empty;

    /// <summary>The snapshot of the issue at creation; null until it is built.</summary>
    public IssueFeatures? Features { get; private set; }

    /// <summary>The timeline ordered by <see cref="StatusInterval.Seq"/>.</summary>
    public IReadOnlyList<StatusInterval> Intervals => _intervals;

    /// <summary>A new issue: not completed and not eligible until its timeline is set and <see cref="Recalculate"/> runs.</summary>
    public static Issue Create(Guid projectId, IssueCurrentState state, DateTimeOffset now)
    {
        Guard.NotEmpty(projectId);
        Validate(state);

        return new Issue(Ids.New(), projectId, state, now);
    }

    /// <summary>
    /// Takes over the fields the tracker reports now and revives an issue that was marked as deleted.
    /// Derived values are left alone: run <see cref="Recalculate"/> afterwards.
    /// </summary>
    public void UpdateCurrentState(IssueCurrentState state, DateTimeOffset now)
    {
        Validate(state);
        Guard.Against(state.ExternalId != ExternalId, $"The issue {ExternalId} cannot take over the state of the issue {state.ExternalId}.");

        Apply(state, now);
    }

    /// <summary>The issue is gone from the tracker; its data stays because predictions made from it must remain explainable.</summary>
    public void MarkDeletedInTracker(DateTimeOffset now)
    {
        DeletedInTracker = true;
        LastSyncedAt = now.ToUniversalTime();
    }

    /// <summary>
    /// Replaces the whole timeline. The intervals must follow each other without gaps and overlaps, only the last one may be open,
    /// every one must end after it starts. An empty timeline is allowed (an issue without history). On a violation nothing changes.
    /// </summary>
    public void ReplaceTimeline(IReadOnlyList<IntervalDraft> drafts)
    {
        Guard.NotNull(drafts);
        Guard.Against(drafts.Count > short.MaxValue, "The timeline has too many intervals.");

        for (var i = 0; i < drafts.Count; i++)
        {
            var draft = drafts[i];
            Guard.NotEmpty(draft.StatusId, nameof(drafts));
            Guard.Against(draft.EndAt is { } end && end <= draft.StartAt, $"Interval {i} must end after it starts.");

            if (i == drafts.Count - 1)
            {
                continue;
            }

            Guard.Against(draft.EndAt is null, $"Interval {i} is open, but only the last interval may be open.");
            Guard.Against(draft.EndAt != drafts[i + 1].StartAt, $"Interval {i} must end exactly where interval {i + 1} starts (no gaps, no overlaps, in order).");
        }

        _intervals.Clear();
        for (var i = 0; i < drafts.Count; i++)
        {
            _intervals.Add(new StatusInterval(Id, i, drafts[i]));
        }
    }

    public void ReplaceFeatures(IssueFeatures features)
    {
        Features = Guard.NotNull(features);
    }

    /// <summary>
    /// Derives the completion time, active time, episodes, reopening, primary person and eligibility from the timeline.
    /// Every value is computed before any is assigned, so a data error (an unknown status) leaves the issue unchanged.
    /// The calculation has no timestamp column to keep, hence <paramref name="now"/> is not stored.
    /// </summary>
    public void Recalculate(RecalcContext context, DateTimeOffset now)
    {
        Guard.NotNull(context);

        var drafts = _intervals.OrderBy(interval => interval.Seq).Select(interval => interval.ToDraft()).ToArray();

        var activeTime = ActiveTimeCalculator.Calculate(drafts, context.Statuses, context.Calendar);
        var completedAt = CompletionTime(drafts, context.Statuses);
        var primaryPerson = PrimaryPersonSelector.Select(drafts, activeTime, context.Statuses, context.BotPersonIds);
        var (isEligible, reason) = EligibilityPolicy.Evaluate(
            new IssueFacts(completedAt, drafts.Length > 0, activeTime.ActiveMinutes, Resolution, SnapshotQuality),
            context.Eligibility);

        CompletedAt = completedAt;
        ActiveMinutes = activeTime.ActiveMinutes;
        Episodes = activeTime.Episodes;
        Reopened = activeTime.Reopened;
        PrimaryPersonId = primaryPerson;
        ActiveTimeMappingVersion = context.MappingVersion;
        IsEligible = isEligible;
        IneligibleReason = reason;
    }

    /// <summary>Recomputes the complexity of the snapshot from its stored story points; an issue without a snapshot is left alone.</summary>
    public void ApplyComplexity(ComplexityMapping mapping, int version)
    {
        Guard.NotNull(mapping);

        Features = Features?.WithComplexity(mapping, version);
    }

    /// <summary>
    /// Takes new story points "at the start of work" into the snapshot (they depend on which statuses count as work) and recomputes
    /// the complexity; an issue without a snapshot is left alone.
    /// </summary>
    public void UpdateStoryPointsAtWork(decimal? storyPoints, ComplexityMapping mapping, int version)
    {
        Guard.NotNull(mapping);

        Features = Features?.WithStoryPoints(storyPoints, mapping, version);
    }

    private static void Validate(IssueCurrentState state)
    {
        Guard.NotNull(state);
        Guard.NotEmpty(state.ExternalId, nameof(state.ExternalId));
        Guard.NotEmpty(state.Key, nameof(state.Key));
        Guard.NotEmpty(state.IssueType, nameof(state.IssueType));
        Guard.NotEmpty(state.Summary, nameof(state.Summary));
        Guard.NotEmpty(state.Url, nameof(state.Url));
        Guard.Against(state.OriginalEstimateMinutes < 0, "The original estimate must not be negative.");
        Guard.Against(state.TimeSpentMinutes < 0, "The time spent must not be negative.");
    }

    private void Apply(IssueCurrentState state, DateTimeOffset now)
    {
        ExternalKey = state.Key;
        IssueType = state.IssueType;
        Priority = state.Priority;
        ParentExternalKey = state.ParentKey;
        Summary = state.Summary;
        Description = state.Description ?? string.Empty;
        Components = state.Components.ToArray();
        Labels = state.Labels.ToArray();
        Resolution = state.Resolution;
        OriginalEstimateMinutes = state.OriginalEstimateMinutes;
        StoryPoints = state.StoryPoints;
        TimeSpentMinutes = state.TimeSpentMinutes;
        FinalStatusId = state.FinalStatusId;
        SnapshotQuality = state.SnapshotQuality;
        ExternalUpdatedAt = state.ExternalUpdatedAt.ToUniversalTime();
        Url = state.Url;
        DeletedInTracker = false;
        LastSyncedAt = now.ToUniversalTime();
    }

    // The issue is completed when its history ends with "done": the completion is where that closing run began.
    private static DateTimeOffset? CompletionTime(IntervalDraft[] drafts, IReadOnlyDictionary<Guid, StatusInfo> statuses)
    {
        DateTimeOffset? completedAt = null;
        for (var i = drafts.Length - 1; i >= 0; i--)
        {
            if (!statuses.TryGetValue(drafts[i].StatusId, out var status) || status.Category != TrackerCategory.Done)
            {
                break;
            }

            completedAt = drafts[i].StartAt.ToUniversalTime();
        }

        return completedAt;
    }
}
