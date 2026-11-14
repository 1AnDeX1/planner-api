using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Similarity;

/// <summary>The distance between a request and an issue and what each feature added to it.</summary>
public readonly record struct GowerResult(double Distance, FeatureContribution Contribution);

/// <summary>
/// Gower distance over five features, in the fixed order type, labels, components, complexity, text. A feature that cannot be compared
/// (a value is missing, or both sets are empty) is skipped and the weights of the others are renormalized. The operations are done
/// in exactly the order of the specification, because the ranking compares the results of <c>double</c> arithmetic for equality.
/// </summary>
public static class GowerDistance
{
    /// <summary>The largest difference between two complexities (1 and 10).</summary>
    private const double ComplexityRange = 9.0;

    public static GowerResult Compute(ForecastRequest request, HistoricalIssue issue, Omega omega)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(omega);

        double? type = null;
        if (request.IssueType is { Length: > 0 } requestType && issue.IssueType is { Length: > 0 } issueType)
        {
            type = string.Equals(requestType, issueType, StringComparison.Ordinal) ? 0.0 : 1.0;
        }

        var labels = SetDissimilarity(request.Labels, issue.Labels, bothEmptyIsMissing: true);
        var components = SetDissimilarity(request.Components, issue.Components, bothEmptyIsMissing: true);

        double? complexity = null;
        if (request.Complexity is { } requestComplexity && issue.Complexity is { } issueComplexity)
        {
            complexity = Math.Abs(requestComplexity - issueComplexity) / ComplexityRange;
        }

        // Text needs tokens on both sides (an issue without a single token carries no information about its topic).
        double? text = null;
        if (request.Tokens.Count > 0 && issue.Tokens.Count > 0)
        {
            text = SetDissimilarity(request.Tokens, issue.Tokens, bothEmptyIsMissing: false);
        }

        double num = 0.0;
        double den = 0.0;
        Accumulate(omega.Type, type, ref num, ref den);
        Accumulate(omega.Labels, labels, ref num, ref den);
        Accumulate(omega.Components, components, ref num, ref den);
        Accumulate(omega.Complexity, complexity, ref num, ref den);
        Accumulate(omega.Text, text, ref num, ref den);

        if (den == 0.0)
        {
            return new GowerResult(1.0, new FeatureContribution(null, null, null, null, null));
        }

        return new GowerResult(
            num / den,
            new FeatureContribution(
                Contribution(omega.Type, type, den),
                Contribution(omega.Labels, labels, den),
                Contribution(omega.Components, components, den),
                Contribution(omega.Complexity, complexity, den),
                Contribution(omega.Text, text, den)));
    }

    /// <summary><c>1 − |A∩B| / |A∪B|</c>; null when both sets are empty and that means "nothing to compare".</summary>
    internal static double? SetDissimilarity(IReadOnlySet<string> left, IReadOnlySet<string> right, bool bothEmptyIsMissing)
    {
        if (bothEmptyIsMissing && left.Count == 0 && right.Count == 0)
        {
            return null;
        }

        var common = CommonCount(left, right);
        var union = left.Count + right.Count - common;
        return 1.0 - (double)common / union;
    }

    internal static int CommonCount(IReadOnlySet<string> left, IReadOnlySet<string> right)
    {
        var (small, large) = left.Count <= right.Count ? (left, right) : (right, left);
        var common = 0;
        foreach (var item in small)
        {
            if (large.Contains(item))
            {
                common++;
            }
        }

        return common;
    }

    private static void Accumulate(double weight, double? dissimilarity, ref double num, ref double den)
    {
        if (dissimilarity is { } delta && weight > 0)
        {
            num += weight * delta;
            den += weight;
        }
    }

    private static double? Contribution(double weight, double? dissimilarity, double den)
        => dissimilarity is { } delta && weight > 0 ? weight * delta / den : null;
}
