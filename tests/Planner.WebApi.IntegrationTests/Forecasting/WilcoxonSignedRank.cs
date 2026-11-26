namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The Wilcoxon signed-rank test for paired samples, written here on purpose (plan 14: no statistics packages). Zero differences are dropped,
/// ties get the average rank, the p-value comes from the normal approximation with the tie correction and the continuity correction
/// (two-sided). With fewer than 10 non-zero pairs the approximation is not trustworthy and the p-value is reported as 1.
/// </summary>
public static class WilcoxonSignedRank
{
    public readonly record struct Result(int Pairs, double WPlus, double WMinus, double Z, double PValue, double MedianDifference);

    /// <summary>Tests whether the differences <c>a[i] - b[i]</c> are centred on zero.</summary>
    public static Result Test(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count != b.Count)
        {
            throw new ArgumentException("The samples must be paired.");
        }

        var differences = a.Zip(b, (x, y) => x - y).ToArray();
        var medianDifference = Median(differences);
        var nonZero = differences.Where(d => d != 0).ToArray();
        var n = nonZero.Length;
        if (n == 0)
        {
            return new Result(0, 0, 0, 0, 1, medianDifference);
        }

        var order = Enumerable.Range(0, n).OrderBy(i => Math.Abs(nonZero[i])).ToArray();
        var ranks = new double[n];
        double tieCorrection = 0;
        for (var start = 0; start < n;)
        {
            var end = start;
            while (end + 1 < n && Math.Abs(nonZero[order[end + 1]]) == Math.Abs(nonZero[order[start]]))
            {
                end++;
            }

            var average = ((start + 1) + (end + 1)) / 2.0;
            for (var k = start; k <= end; k++)
            {
                ranks[order[k]] = average;
            }

            var ties = end - start + 1;
            tieCorrection += ((double)ties * ties * ties) - ties;
            start = end + 1;
        }

        double wPlus = 0;
        double wMinus = 0;
        for (var i = 0; i < n; i++)
        {
            if (nonZero[i] > 0)
            {
                wPlus += ranks[i];
            }
            else
            {
                wMinus += ranks[i];
            }
        }

        if (n < 10)
        {
            return new Result(n, wPlus, wMinus, 0, 1, medianDifference);
        }

        var mean = n * (n + 1) / 4.0;
        var variance = (n * (n + 1.0) * ((2 * n) + 1) / 24.0) - (tieCorrection / 48.0);
        if (variance <= 0)
        {
            return new Result(n, wPlus, wMinus, 0, 1, medianDifference);
        }

        var deviation = wPlus - mean;
        var corrected = deviation == 0 ? 0 : deviation - (Math.Sign(deviation) * 0.5);
        var z = corrected / Math.Sqrt(variance);
        var p = Math.Min(1, 2 * (1 - NormalCdf(Math.Abs(z))));
        return new Result(n, wPlus, wMinus, z, p, medianDifference);
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    // The standard normal distribution function (Abramowitz and Stegun 7.1.26 through erf; the error is below 1.5e-7).
    private static double NormalCdf(double x) => 0.5 * (1 + Erf(x / Math.Sqrt(2)));

    private static double Erf(double x)
    {
        var sign = Math.Sign(x);
        x = Math.Abs(x);
        const double a1 = 0.254829592;
        const double a2 = -0.284496736;
        const double a3 = 1.421413741;
        const double a4 = -1.453152027;
        const double a5 = 1.061405429;
        const double p = 0.3275911;
        var t = 1.0 / (1.0 + (p * x));
        var y = 1.0 - ((((((((a5 * t) + a4) * t) + a3) * t) + a2) * t) + a1) * t * Math.Exp(-x * x);
        return sign * y;
    }
}
