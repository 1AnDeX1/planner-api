using Planner.Domain.Forecasting.Clustering;

namespace Planner.Domain.Forecasting.Similarity;

public static class Cosine
{
    /// <summary>The cosine of two sets taken as binary vectors: <c>|A∩B| / √(|A|·|B|)</c>; 0 when either is empty.</summary>
    public static double OfSets(IReadOnlySet<string> left, IReadOnlySet<string> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (left.Count == 0 || right.Count == 0)
        {
            return 0.0;
        }

        var (small, large) = left.Count <= right.Count ? (left, right) : (right, left);
        var common = small.Count(large.Contains);
        return common / Math.Sqrt((double)left.Count * right.Count);
    }

    /// <summary>The dot product of two unit vectors, held inside [0, 1] against rounding (all the vectors here have non-negative entries).</summary>
    public static double OfUnit(SparseVector left, SparseVector right) => Math.Clamp(SparseVector.Dot(left, right), 0.0, 1.0);
}
