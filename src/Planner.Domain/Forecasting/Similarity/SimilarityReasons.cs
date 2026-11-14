using System.Globalization;
using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.Forecasting.Similarity;

/// <summary>"Why is this issue similar": a short list of codes the client turns into text. The order of the items is fixed.</summary>
public static class SimilarityReasons
{
    /// <summary>The most shared terms listed in one reason.</summary>
    public const int MaxTerms = 5;

    private const int MinSharedTerms = 2;

    public static IReadOnlyList<SimilarityReason> Explain(ForecastRequest request, HistoricalIssue issue)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(issue);

        var reasons = new List<SimilarityReason>();

        if (request.IssueType is { Length: > 0 } requestType && issue.IssueType is { Length: > 0 } issueType
            && string.Equals(requestType, issueType, StringComparison.Ordinal))
        {
            reasons.Add(new SimilarityReason(SimilarityReasonCode.SameType, null));
        }

        foreach (var component in Shared(request.Components, issue.Components))
        {
            reasons.Add(new SimilarityReason(SimilarityReasonCode.SharedComponent, component));
        }

        foreach (var label in Shared(request.Labels, issue.Labels))
        {
            reasons.Add(new SimilarityReason(SimilarityReasonCode.SharedLabel, label));
        }

        if (request.Complexity is { } requestComplexity && issue.Complexity is { } issueComplexity
            && Math.Abs(requestComplexity - issueComplexity) <= 1)
        {
            reasons.Add(new SimilarityReason(SimilarityReasonCode.SimilarComplexity, issueComplexity.ToString(CultureInfo.InvariantCulture)));
        }

        var terms = Shared(request.Tokens, issue.Tokens);
        if (terms.Length >= MinSharedTerms)
        {
            reasons.Add(new SimilarityReason(SimilarityReasonCode.SharedTerms, string.Join(',', terms.Take(MaxTerms))));
        }

        return reasons;
    }

    // The common values in ordinal order, so that the output does not depend on the order a set enumerates in.
    private static string[] Shared(IReadOnlySet<string> left, IReadOnlySet<string> right)
    {
        var (small, large) = left.Count <= right.Count ? (left, right) : (right, left);
        var shared = small.Where(large.Contains).ToArray();
        Array.Sort(shared, StringComparer.Ordinal);
        return shared;
    }
}
