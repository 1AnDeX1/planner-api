using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.Predictions;

/// <summary>
/// An analog of a forecast, or one of the nearest issues of a refusal (docs/DATABASE.md, 4.12). Identified by
/// <c>(PredictionId, AnalogIssueId)</c>; it has no id of its own. The time, the estimate and the completion date are snapshots
/// taken when the forecast was made, so that what is shown does not change when the history is recomputed. Part of the
/// <see cref="Prediction"/> aggregate and read-only outside of it.
/// </summary>
public sealed class PredictionAnalog
{
    /// <summary>For ORM materialization only.</summary>
    private PredictionAnalog()
    {
    }

    internal PredictionAnalog(
        Guid predictionId,
        Guid analogIssueId,
        AnalogKind kind,
        int rank,
        double distance,
        double similarity,
        double weight,
        int activeMinutes,
        int? originalEstimateMinutes,
        DateTimeOffset completedAt,
        WeightHint weightHint,
        bool excludedByUser,
        ExclusionReason? exclusionReason,
        string? exclusionNote,
        bool addedManually,
        IReadOnlyList<SimilarityReason> whySimilar,
        FeatureContribution? contribution)
    {
        PredictionId = predictionId;
        AnalogIssueId = analogIssueId;
        Kind = kind;
        Rank = rank;
        Distance = distance;
        Similarity = similarity;
        Weight = weight;
        ActiveMinutes = activeMinutes;
        OriginalEstimateMinutes = originalEstimateMinutes;
        CompletedAt = completedAt.ToUniversalTime();
        WeightHint = weightHint;
        ExcludedByUser = excludedByUser;
        ExclusionReason = exclusionReason;
        ExclusionNote = exclusionNote;
        AddedManually = addedManually;
        WhySimilar = whySimilar;
        Contribution = contribution;
    }

    public Guid PredictionId { get; private set; }

    public Guid AnalogIssueId { get; private set; }

    public AnalogKind Kind { get; private set; }

    public int Rank { get; private set; }

    public double Distance { get; private set; }

    public double Similarity { get; private set; }

    /// <summary>The normalized weight; 0 for an excluded analog and for a nearest issue.</summary>
    public double Weight { get; private set; }

    public int ActiveMinutes { get; private set; }

    public int? OriginalEstimateMinutes { get; private set; }

    public DateTimeOffset CompletedAt { get; private set; }

    public WeightHint WeightHint { get; private set; }

    public bool ExcludedByUser { get; private set; }

    public ExclusionReason? ExclusionReason { get; private set; }

    public string? ExclusionNote { get; private set; }

    public bool AddedManually { get; private set; }

    public IReadOnlyList<SimilarityReason> WhySimilar { get; private set; } = [];

    /// <summary>Null for a nearest issue.</summary>
    public FeatureContribution? Contribution { get; private set; }
}
