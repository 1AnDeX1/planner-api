namespace Planner.Domain.Forecasting.Model;

/// <summary>How much the user wants an analog to count: a factor of 0.5, 1 or 2 on its weight.</summary>
public enum WeightHint
{
    Less,
    Normal,
    More,
}

public enum ForecastStatus
{
    Ok,
    Abstained,
}

/// <summary>Why no forecast was made. The order of the checks is the order of the members.</summary>
public enum AbstainReason
{
    NoHistory,
    TooFewIssues,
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

/// <summary>Which engine produced the numbers. Later plans add <c>Combined</c> and <c>MethodA</c>.</summary>
public enum ForecastSource
{
    Simple,
}

public enum SimilarityReasonCode
{
    SameType,
    SharedComponent,
    SharedLabel,
    SimilarComplexity,
    SharedTerms,
}
