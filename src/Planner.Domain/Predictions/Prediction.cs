using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.Predictions;

/// <summary>
/// A saved forecast and the user's work on it (docs/DATABASE.md, 4.11). Private to its author. Created with the result of an engine;
/// a recalculation (<see cref="Recalculate"/>) raises the revision, remembers the numbers it replaces and swaps the analogs.
/// The project, the author, the moment of the forecast (<see cref="AsOf"/>) and the parameter snapshot never change, so that
/// two revisions differ only by what the user did and by the history.
/// </summary>
public sealed class Prediction : AggregateRoot
{
    private readonly List<PredictionAnalog> _analogs = [];

    /// <summary>For ORM materialization only.</summary>
    private Prediction()
    {
    }

    private Prediction(Guid id) : base(id)
    {
    }

    public Guid ProjectId { get; private set; }

    /// <summary>Null after the author's account was deleted.</summary>
    public Guid? CreatedByUserId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public int Revision { get; private set; }

    // The input. The new issue may not exist in the tracker yet.
    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string? IssueType { get; private set; }

    public IReadOnlyList<string> Components { get; private set; } = [];

    public IReadOnlyList<string> Labels { get; private set; } = [];

    public int? UserEstimateMinutes { get; private set; }

    /// <summary>The moment of the forecast: analogs are only issues completed strictly before it.</summary>
    public DateTimeOffset AsOf { get; private set; }

    // The feedback loop (plan 10): the issue of the tracker the user says this forecast was for, and what it really took.
    /// <summary>The key of the issue the author linked the forecast to (upper case); the issue may not be imported yet.</summary>
    public string? LinkedExternalKey { get; private set; }

    /// <summary>The imported issue with that key; null until the import has seen it.</summary>
    public Guid? LinkedIssueId { get; private set; }

    /// <summary>How the link was made; <see cref="LinkSource.Manual"/> while there is none.</summary>
    public LinkSource LinkedSource { get; private set; }

    /// <summary>Active minutes of the linked issue once it is completed and usable; null before that and again if it stops being true.</summary>
    public int? ActualEffortMinutes { get; private set; }

    public DateTimeOffset? ActualFilledAt { get; private set; }

    /// <summary>Whether the actual time lies in [P15, P85]; null without an actual time or for a refusal.</summary>
    public bool? WithinRange => IsWithinRange(Status, P15Minutes, P85Minutes, ActualEffortMinutes);

    /// <summary>Actual time divided by the median; null without an actual time or for a refusal.</summary>
    public double? ActualToP50 => P50Minutes is > 0 && ActualEffortMinutes is { } actual ? (double)actual / P50Minutes.Value : null;

    /// <summary>Actual time divided by the user's own estimate ("plan / fact"); null without either.</summary>
    public double? ActualToUserEstimate => UserEstimateMinutes is > 0 && ActualEffortMinutes is { } actual ? (double)actual / UserEstimateMinutes.Value : null;

    // The result.
    public ForecastStatus Status { get; private set; }

    public AbstainReason? AbstainReason { get; private set; }

    public int? P15Minutes { get; private set; }

    public int? P50Minutes { get; private set; }

    public int? P85Minutes { get; private set; }

    public ForecastSource? Source { get; private set; }

    public Confidence? Confidence { get; private set; }

    public double? RiskExceedProbability { get; private set; }

    public RiskLevel? RiskLevel { get; private set; }

    /// <summary>The issues the percentiles are made of: the cluster minus the excluded plus the added by hand (the basis of a refusal's message too).</summary>
    public int AnalogCount { get; private set; }

    /// <summary>
    /// The <see cref="AnalogCount"/> times the percentiles were made of, in ascending order (plan 16): what a sprint plan draws from. Null for a
    /// refusal and for a forecast saved before plan 16, until it is calculated again. The stored analogs are only the shown part of it.
    /// </summary>
    public IReadOnlyList<int>? SampleMinutes { get; private set; }

    // The cluster of the new issue; all of it is null for a refusal and for a forecast of the earlier engine (<c>simple</c>).
    public int? ClusterSize { get; private set; }

    public double? ClusterSimilarity { get; private set; }

    public bool? ClusterMerged { get; private set; }

    /// <summary>The space the text was compared in; null for a forecast of the earlier engine.</summary>
    public TextMode? TextModeUsed { get; private set; }

    /// <summary>Why the mode is <c>words</c> although the project asked for <c>claude</c>; null otherwise.</summary>
    public TextFallbackReason? TextFallback { get; private set; }

    /// <summary>The concepts of the new issue (mode <c>claude</c> only); kept so that a recalculation does not ask the model again.</summary>
    public IReadOnlyList<string>? Concepts { get; private set; }

    public string Engine { get; private set; } = string.Empty;

    public string ModelVersion { get; private set; } = string.Empty;

    /// <summary>The snapshot of the forecast parameters the result was calculated with.</summary>
    public ForecastParameters Parameters { get; private set; } = ForecastParameters.Default;

    public string ParamsHash { get; private set; } = string.Empty;

    /// <summary>
    /// The features of the history the forecast compares with (plan 20): <see cref="FeatureVariant.Final"/> when the author said they are
    /// confident in the task. Part of the snapshot and of <see cref="ParamsHash"/>; a recalculation keeps it.
    /// </summary>
    public FeatureVariant FeatureVariant { get; private set; }

    /// <summary>The switch "I am confident in the task" as the API shows it.</summary>
    public bool ConfidentInTask => FeatureVariant == FeatureVariant.Final;

    /// <summary><c>project.index_version</c> of the history this revision was calculated from.</summary>
    public int IndexVersion { get; private set; }

    /// <summary>The numbers of the revision before the last recalculation; null for the first revision.</summary>
    public PreviousResult? PreviousResult { get; private set; }

    public IReadOnlyCollection<PredictionAnalog> Analogs => _analogs;

    /// <summary>
    /// What the author did to the analogs, kept whatever the result is (a refusal included). The only source of truth about these actions: the
    /// flags of <see cref="Analogs"/> are for showing them and say nothing about an issue that is not among the rows.
    /// </summary>
    public UserActions UserActions { get; private set; } = UserActions.None;

    /// <param name="actions">The actions the result was calculated with; <see cref="UserActions.None"/> for a new forecast of the application.</param>
    public static Prediction Create(
        Guid projectId,
        Guid authorUserId,
        PredictionInput input,
        ForecastParameters parameters,
        int indexVersion,
        DateTimeOffset asOf,
        ForecastResult result,
        UserActions actions,
        DateTimeOffset now,
        FeatureVariant featureVariant = FeatureVariant.Creation)
    {
        Guard.NotEmpty(projectId);
        Guard.NotEmpty(authorUserId);
        Guard.NotNull(input);
        Guard.NotNull(parameters);
        Guard.NotNull(result);
        Guard.NotNull(actions);
        EnsureValidInput(input);
        EnsureValidResult(result);
        Guard.Against(!Enum.IsDefined(featureVariant), "Unknown feature variant.");

        var prediction = new Prediction(Ids.New())
        {
            ProjectId = projectId,
            CreatedByUserId = authorUserId,
            CreatedAt = ToStoredPrecision(now),
            UpdatedAt = ToStoredPrecision(now),
            Revision = 1,
            Title = input.Title,
            Description = input.Description,
            IssueType = input.IssueType,
            Components = [.. input.Components],
            Labels = [.. input.Labels],
            AsOf = ToStoredPrecision(asOf),
            Parameters = parameters,
            ParamsHash = parameters.Hash(featureVariant),
            FeatureVariant = featureVariant,
        };

        prediction.ApplyInputEstimate(input.UserEstimateMinutes);
        prediction.ApplyResult(result, indexVersion, actions);
        return prediction;
    }

    /// <summary>
    /// A new revision. Only the estimate of <paramref name="input"/> may differ from the stored input; the moment of the forecast
    /// and the parameter snapshot stay. <paramref name="actions"/> is the new state of the author's actions as a whole (the caller keeps what
    /// was not changed) and is stored also when the result is a refusal. The analogs are replaced as a whole; the repository saves that (see
    /// <c>IPredictionRepository.ReplaceAnalogsAsync</c>).
    /// </summary>
    public void Recalculate(
        PredictionInput input,
        int indexVersion,
        ForecastResult result,
        UserActions actions,
        DateTimeOffset now)
    {
        Guard.NotNull(input);
        Guard.NotNull(result);
        Guard.NotNull(actions);
        EnsureValidInput(input);
        EnsureValidResult(result);
        Guard.Against(!SameDescription(input), "Only the estimate of a forecast can change; its description cannot.");

        PreviousResult = new PreviousResult(Revision, P15Minutes, P50Minutes, P85Minutes, RiskLevel, RiskExceedProbability, Source);
        Revision++;
        UpdatedAt = ToStoredPrecision(now);

        ApplyInputEstimate(input.UserEstimateMinutes);
        ApplyResult(result, indexVersion, actions);
    }

    /// <summary>The same rule for rows that are not loaded as aggregates (the list of forecasts).</summary>
    public static bool? IsWithinRange(ForecastStatus status, int? p15Minutes, int? p85Minutes, int? actualMinutes)
        => status == ForecastStatus.Ok && p15Minutes is { } low && p85Minutes is { } high && actualMinutes is { } actual
            ? low <= actual && actual <= high
            : null;

    /// <summary>
    /// Links the forecast to the issue with this key. <paramref name="issueId"/> is the imported issue, or null when the tracker knows it
    /// and the import does not yet. A forecast that already has an actual time cannot be linked again (the fact would be someone else's).
    /// Linking again to another key replaces the link (and how it was made). The numbers and the revision do not change.
    /// </summary>
    public void LinkTo(string issueKey, Guid? issueId, DateTimeOffset now, LinkSource source = LinkSource.Manual)
    {
        Guard.NotEmpty(issueKey);
        Guard.Against(ActualEffortMinutes is not null, "A forecast that has an actual time cannot be linked again.");
        Guard.Against(issueId == Guid.Empty, "The issue id must not be empty.");

        LinkedExternalKey = issueKey;
        LinkedIssueId = issueId;
        LinkedSource = source;
        UpdatedAt = ToStoredPrecision(now);
    }

    /// <summary>Removes the link. A forecast that has an actual time keeps its link: the fact belongs to it.</summary>
    public void Unlink(DateTimeOffset now)
    {
        Guard.Against(ActualEffortMinutes is not null, "A forecast that has an actual time cannot be unlinked.");

        if (LinkedExternalKey is null && LinkedIssueId is null)
        {
            return;
        }

        LinkedExternalKey = null;
        LinkedIssueId = null;
        LinkedSource = LinkSource.Manual;
        UpdatedAt = ToStoredPrecision(now);
    }

    /// <summary>Records what the linked issue really took. Needs a link: an actual time without an issue is meaningless.</summary>
    public void ApplyActual(int effortMinutes, DateTimeOffset now)
    {
        Guard.Against(LinkedExternalKey is null, "An actual time needs a linked issue.");
        Guard.Against(effortMinutes <= 0, "The actual effort must be above zero.");

        ActualEffortMinutes = effortMinutes;
        ActualFilledAt = ToStoredPrecision(now);
    }

    /// <summary>Forgets the actual time (the issue was reopened, or is no longer usable). The link stays.</summary>
    public void ClearActual()
    {
        ActualEffortMinutes = null;
        ActualFilledAt = null;
    }

    /// <summary>The stored input, which a recalculation passes back with the estimate the user chose.</summary>
    public PredictionInput ToInput()
        => new(Title, Description, IssueType, Components, Labels, UserEstimateMinutes);

    /// <summary>
    /// UTC, to the microsecond: the precision the database keeps. The aggregate keeps what it will store, so that a forecast read back
    /// is equal to the one just made; callers use the same value for the moment they run the engine at.
    /// </summary>
    public static DateTimeOffset ToStoredPrecision(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % (TimeSpan.TicksPerMillisecond / 1000)), TimeSpan.Zero);
    }

    private void ApplyInputEstimate(int? estimate)
    {
        Guard.Against(estimate is <= 0, "The estimate must be positive.");
        UserEstimateMinutes = estimate;
    }

    private void ApplyResult(ForecastResult result, int indexVersion, UserActions actions)
    {
        UserActions = actions;
        Status = result.Status;
        AbstainReason = result.AbstainReason;
        P15Minutes = result.P15Minutes;
        P50Minutes = result.P50Minutes;
        P85Minutes = result.P85Minutes;
        Source = result.Source;
        Confidence = result.Confidence;
        RiskExceedProbability = result.Risk?.ExceedProbability;
        RiskLevel = result.Risk?.Level;
        AnalogCount = result.AnalogCount;
        SampleMinutes = result.SampleMinutes is { } sample ? [.. sample] : null;
        ClusterSize = result.Cluster?.Size;
        ClusterSimilarity = result.Cluster?.Similarity;
        ClusterMerged = result.Cluster?.Merged;
        TextModeUsed = result.TextModeUsed;
        TextFallback = result.TextFallback;
        Concepts = result.Concepts is { Count: > 0 } ? [.. result.Concepts] : null;
        Engine = result.Engine;
        ModelVersion = result.ModelVersion;
        IndexVersion = indexVersion;

        _analogs.Clear();
        _analogs.AddRange(BuildAnalogs(result, actions));
    }

    private IEnumerable<PredictionAnalog> BuildAnalogs(ForecastResult result, UserActions actions)
    {
        if (result.Status == ForecastStatus.Ok)
        {
            var exclusions = actions.Excluded.ToDictionary(item => item.IssueId);
            foreach (var analog in result.Analogs)
            {
                var info = analog.Excluded ? exclusions.GetValueOrDefault(analog.IssueId) : null;
                yield return new PredictionAnalog(
                    Id,
                    analog.IssueId,
                    AnalogKind.Analog,
                    analog.Rank,
                    analog.Similarity,
                    analog.TargetMinutes,
                    analog.TargetSource,
                    analog.OriginalEstimateMinutes,
                    analog.CompletedAt,
                    analog.Excluded,
                    info?.Reason,
                    info?.Note,
                    analog.AddedManually,
                    analog.WhySimilar);
            }

            yield break;
        }

        // A refusal keeps the nearest issues only; what the user did to the analogs is in UserActions.
        foreach (var nearest in result.Nearest)
        {
            yield return new PredictionAnalog(
                Id,
                nearest.IssueId,
                AnalogKind.Nearest,
                nearest.Rank,
                nearest.Similarity,
                nearest.TargetMinutes,
                nearest.TargetSource,
                nearest.OriginalEstimateMinutes,
                nearest.CompletedAt,
                false,
                null,
                null,
                false,
                null);
        }
    }

    private bool SameDescription(PredictionInput input)
        => string.Equals(input.Title, Title, StringComparison.Ordinal)
           && string.Equals(input.Description, Description, StringComparison.Ordinal)
           && string.Equals(input.IssueType, IssueType, StringComparison.Ordinal)
           && input.Components.SequenceEqual(Components, StringComparer.Ordinal)
           && input.Labels.SequenceEqual(Labels, StringComparer.Ordinal);

    private static void EnsureValidInput(PredictionInput input)
    {
        Guard.NotEmpty(input.Title);
        Guard.NotNull(input.Components);
        Guard.NotNull(input.Labels);
        Guard.Against(input.UserEstimateMinutes is <= 0, "The estimate must be positive.");
    }

    // The same rules as the CHECK constraints of the table.
    private static void EnsureValidResult(ForecastResult result)
    {
        Guard.Against(
            (result.Status == ForecastStatus.Ok) != (result.P50Minutes is not null),
            "A forecast has a median exactly when it is ok.");
        Guard.Against(
            (result.Status == ForecastStatus.Abstained) != (result.AbstainReason is not null),
            "A forecast has a reason exactly when it is a refusal.");

        if (result.P15Minutes is { } p15 && result.P50Minutes is { } p50 && result.P85Minutes is { } p85)
        {
            Guard.Against(!(p15 <= p50 && p50 <= p85), "The percentiles must not decrease.");
        }

        Guard.Against(
            result.Status == ForecastStatus.Ok && (result.P15Minutes is null || result.P85Minutes is null),
            "An ok forecast has all three percentiles.");
        if (result.SampleMinutes is { } sample)
        {
            Guard.Against(result.Status != ForecastStatus.Ok, "Only an ok forecast keeps a sample.");
            Guard.Against(sample.Count != result.AnalogCount, "The sample holds the time of every analog.");
            Guard.Against(
                sample.Where((minutes, index) => minutes <= 0 || (index > 0 && minutes < sample[index - 1])).Any(),
                "The sample holds positive times in ascending order.");
        }

        // Written as a negation so that NaN fails too.
        Guard.Against(
            result.Risk is { } risk && !(risk.ExceedProbability >= 0 && risk.ExceedProbability <= 1),
            "The probability of exceeding the estimate is between 0 and 1.");
    }
}
