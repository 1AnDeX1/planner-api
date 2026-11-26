using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;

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
        double similarity,
        int targetMinutes,
        TargetSource targetSource,
        int? originalEstimateMinutes,
        DateTimeOffset completedAt,
        bool excludedByUser,
        ExclusionReason? exclusionReason,
        string? exclusionNote,
        bool addedManually,
        BlockSimilarity? whySimilar)
    {
        PredictionId = predictionId;
        AnalogIssueId = analogIssueId;
        Kind = kind;
        Rank = rank;
        Similarity = similarity;
        TargetMinutes = targetMinutes;
        TargetSource = targetSource;
        OriginalEstimateMinutes = originalEstimateMinutes;
        CompletedAt = completedAt.ToUniversalTime();
        ExcludedByUser = excludedByUser;
        ExclusionReason = exclusionReason;
        ExclusionNote = exclusionNote;
        AddedManually = addedManually;
        WhySimilar = whySimilar;
    }

    public Guid PredictionId { get; private set; }

    public Guid AnalogIssueId { get; private set; }

    public AnalogKind Kind { get; private set; }

    public int Rank { get; private set; }

    /// <summary>The cosine between the new issue and this one.</summary>
    public double Similarity { get; private set; }

    public int TargetMinutes { get; private set; }

    /// <summary>Where <see cref="TargetMinutes"/> came from (a snapshot, like the minutes).</summary>
    public TargetSource TargetSource { get; private set; }

    public int? OriginalEstimateMinutes { get; private set; }

    public DateTimeOffset CompletedAt { get; private set; }

    public bool ExcludedByUser { get; private set; }

    public ExclusionReason? ExclusionReason { get; private set; }

    public string? ExclusionNote { get; private set; }

    public bool AddedManually { get; private set; }

    /// <summary>The cosines of the three blocks; null for a nearest issue and for an analog of the earlier engine.</summary>
    public BlockSimilarity? WhySimilar { get; private set; }
}
