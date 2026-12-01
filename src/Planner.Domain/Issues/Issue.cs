using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>
/// An issue of a project as the tracker reports it, with the "at creation" snapshot used for similarity and the values derived from them:
/// the target time (<see cref="TargetTimeResolver"/>: logged time, else the original estimate) and eligibility. There is no history of
/// statuses: whether the issue is done and when it was completed come from the tracker (<see cref="IsDone"/>, <see cref="CompletedAt"/>).
/// Invariants (also CHECK constraints of the table): an eligible issue is done, has a completion time and a target time; a non-eligible
/// one has a reason; the target minutes and their source are both set or both empty.
/// </summary>
public sealed class Issue : AggregateRoot
{
    /// <summary>For ORM materialization only.</summary>
    private Issue()
    {
    }

    private Issue(Guid id, Guid projectId, IssueCurrentState state, EligibilitySettings settings, DateTimeOffset now) : base(id)
    {
        ProjectId = projectId;
        ExternalId = state.ExternalId;
        CreatedAt = state.CreatedAt.ToUniversalTime();
        Apply(state, settings, now);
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

    /// <summary>The tracker's "done" category (a built-in flag, not a setting).</summary>
    public bool IsDone { get; private set; }

    /// <summary>When the tracker says the issue was completed (resolution date, else the date its category became done); never the last update.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>The tracker gave a completion date earlier than the creation; it was not taken.</summary>
    public bool CompletionBeforeCreated { get; private set; }

    public string? Resolution { get; private set; }

    /// <summary>The original estimate: the second source of the target time and the "plan" of the plan/fact view.</summary>
    public int? OriginalEstimateMinutes { get; private set; }

    /// <summary>The current story points (for display only: the snapshot has the ones that count).</summary>
    public decimal? StoryPoints { get; private set; }

    /// <summary>The logged time (issue-level <c>timespent</c>): the total of all who logged, the effort, not the duration. No records by author are kept.</summary>
    public int? TimeSpentMinutes { get; private set; }

    /// <summary>The assignee at completion. Never exposed with analogs.</summary>
    public Guid? PrimaryPersonId { get; private set; }

    /// <summary>The target variable: logged time when above zero, else the estimate; null when neither (see <see cref="TargetTimeResolver"/>).</summary>
    public int? TargetMinutes { get; private set; }

    public TargetSource? TargetSource { get; private set; }

    public bool IsEligible { get; private set; }

    public IneligibleReason? IneligibleReason { get; private set; }

    public SnapshotQuality SnapshotQuality { get; private set; }

    public bool DeletedInTracker { get; private set; }

    public DateTimeOffset ExternalUpdatedAt { get; private set; }

    public DateTimeOffset LastSyncedAt { get; private set; }

    public string Url { get; private set; } = string.Empty;

    /// <summary>The snapshot of the issue at creation; null until it is built.</summary>
    public IssueFeatures? Features { get; private set; }

    /// <summary>
    /// The features of the issue as it is now in the tracker (variant <c>final</c>, plan 20); rebuilt from the current fields every time the
    /// issue is created or takes over a new state. Null for an issue loaded from a database written before plan 20 until it is rebuilt
    /// (<see cref="RebuildFinalFeatures"/>).
    /// </summary>
    public IssueFeatures? FinalFeatures { get; private set; }

    /// <summary>Whether <see cref="FinalFeatures"/> exist and were built by the current algorithm.</summary>
    public bool HasCurrentFinalFeatures => FinalFeatures?.FeatureVersion == IssueFeatures.CurrentVersion;

    /// <summary>A new issue, with its target time and eligibility derived from what the tracker reports.</summary>
    public static Issue Create(Guid projectId, IssueCurrentState state, EligibilitySettings settings, DateTimeOffset now)
    {
        Guard.NotEmpty(projectId);
        Validate(state);
        Guard.NotNull(settings);

        return new Issue(Ids.New(), projectId, state, settings, now);
    }

    /// <summary>
    /// Takes over the fields the tracker reports now (logged time and estimate included: the target time and the eligibility follow
    /// them) and revives an issue that was marked as deleted.
    /// </summary>
    public void UpdateCurrentState(IssueCurrentState state, EligibilitySettings settings, DateTimeOffset now)
    {
        Validate(state);
        Guard.NotNull(settings);
        Guard.Against(state.ExternalId != ExternalId, $"The issue {ExternalId} cannot take over the state of the issue {state.ExternalId}.");

        Apply(state, settings, now);
    }

    /// <summary>The issue is gone from the tracker; its data stays because predictions made from it must remain explainable.</summary>
    public void MarkDeletedInTracker(DateTimeOffset now)
    {
        DeletedInTracker = true;
        LastSyncedAt = now.ToUniversalTime();
    }

    public void ReplaceFeatures(IssueFeatures features)
    {
        Guard.NotNull(features);

        // The concepts belong to the text: they stay while the summary and the description do.
        Features = features.CarryConceptsFrom(Features);
    }

    /// <summary>
    /// Builds <see cref="FinalFeatures"/> again from the current fields of the issue (never from the tracker). The concepts stay when the text
    /// did not change; otherwise those of the snapshot at creation are taken when it has the same text (no new request to the service).
    /// </summary>
    public void RebuildFinalFeatures(DateTimeOffset now)
    {
        var final = IssueFeaturesBuilder.BuildFinal(IssueType, Components, Labels, Summary, Description, now).CarryConceptsFrom(FinalFeatures);
        if (final.ConceptsVersion is null && Features is not null)
        {
            final = final.CarryConceptsFrom(Features);
        }

        FinalFeatures = final;
    }

    /// <summary>Recomputes the complexity of the snapshot from its stored story points; an issue without a snapshot is left alone.</summary>
    public void ApplyComplexity(ComplexityMapping mapping, int version)
    {
        Guard.NotNull(mapping);

        Features = Features?.WithComplexity(mapping, version);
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
        Guard.Against(state.CompletedAt is not null && !state.IsDone, "A completion date needs a done issue.");
        Guard.Against(state.CompletedAt is { } completed && completed < state.CreatedAt, "The completion date must not be earlier than the creation.");
    }

    private void Apply(IssueCurrentState state, EligibilitySettings settings, DateTimeOffset now)
    {
        ExternalKey = state.Key;
        IssueType = state.IssueType;
        Priority = state.Priority;
        ParentExternalKey = state.ParentKey;
        Summary = state.Summary;
        Description = state.Description ?? string.Empty;
        Components = state.Components.ToArray();
        Labels = state.Labels.ToArray();
        IsDone = state.IsDone;
        CompletedAt = state.IsDone ? state.CompletedAt?.ToUniversalTime() : null;
        CompletionBeforeCreated = state.IsDone && state.CompletionBeforeCreated;
        Resolution = state.Resolution;
        OriginalEstimateMinutes = state.OriginalEstimateMinutes;
        StoryPoints = state.StoryPoints;
        TimeSpentMinutes = state.TimeSpentMinutes;
        PrimaryPersonId = state.PrimaryPersonId;
        SnapshotQuality = state.SnapshotQuality;
        ExternalUpdatedAt = state.ExternalUpdatedAt.ToUniversalTime();
        Url = state.Url;
        DeletedInTracker = false;
        LastSyncedAt = now.ToUniversalTime();

        Reevaluate(settings);

        // The final variant follows every new state of the issue; the snapshot at creation does not (plan 20).
        RebuildFinalFeatures(now);
    }

    // The target time and the eligibility are a pure function of the stored fields; nothing else decides them.
    private void Reevaluate(EligibilitySettings settings)
    {
        var target = TargetTimeResolver.Resolve(TimeSpentMinutes, OriginalEstimateMinutes);
        var (isEligible, reason) = EligibilityPolicy.Evaluate(
            new IssueFacts(IsDone, CompletedAt, target?.Minutes, Resolution, SnapshotQuality),
            settings);

        TargetMinutes = target?.Minutes;
        TargetSource = target?.Source;
        IsEligible = isEligible;
        IneligibleReason = reason;
    }
}
