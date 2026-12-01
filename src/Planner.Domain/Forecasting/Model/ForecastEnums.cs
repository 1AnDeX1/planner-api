namespace Planner.Domain.Forecasting.Model;

public enum ForecastStatus
{
    Ok,
    Abstained,
}

/// <summary>Why no forecast was made (docs/forecasting.md). The order of the members is the order of the checks.</summary>
public enum AbstainReason
{
    /// <summary>There is no usable completed issue of the requested type.</summary>
    NoHistory,

    /// <summary>The new issue has no content to compare, or it is too far from every cluster of its type.</summary>
    NoSimilar,

    /// <summary>The cluster (after the user's exclusions) has fewer issues than <c>nMin</c>.</summary>
    TooFewIssues,

    /// <summary>The range <c>P85 / P15</c> is wider than <c>wMax</c>.</summary>
    SpreadTooLarge,
}

public enum Confidence
{
    Low,
    Medium,
    High,
}

public enum RiskLevel
{
    Low,
    Medium,
    High,
}

/// <summary>Which engine produced the numbers. <c>Simple</c> exists only for forecasts saved before plan 14; nothing produces it any more.</summary>
public enum ForecastSource
{
    Simple,
    Cluster,
}

/// <summary>How the text of an issue is compared: by its words, or by the normalized concepts Claude extracts from it.</summary>
public enum TextMode
{
    Words,
    Claude,
}

/// <summary>Why a forecast was made in the mode <c>words</c> although <c>claude</c> was requested.</summary>
public enum TextFallbackReason
{
    /// <summary>Fewer than 95 % of the usable issues have their concepts extracted.</summary>
    IndexIncomplete,

    NoKey,

    ApiUnavailable,

    InvalidResponse,
}

/// <summary>
/// Which features of the history a forecast compares the new issue with (plan 20, ADR 0017). The user chooses it with the switch
/// "I am confident in the task" (<c>confidentInTask</c>).
/// </summary>
public enum FeatureVariant
{
    /// <summary>The issues as they were at creation (<c>issue_features</c>): a raw description is compared with raw descriptions. The default.</summary>
    Creation,

    /// <summary>The issues as they are now in the tracker (<c>issue_features_final</c>): a complete description is compared with final ones.</summary>
    Final,
}
