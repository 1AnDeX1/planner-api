using System.Runtime.CompilerServices;

namespace Planner.Domain.Forecasting.Clustering;

/// <summary>The mean silhouette of a clustering on the distance <c>1 − similarity</c>.</summary>
public static class Silhouette
{
    /// <summary>Below this many points the matrix is made on the calling thread.</summary>
    private const int ParallelFrom = 256;

    /// <summary>The matrix of similarities of every pair of the points (symmetric, built once and reused for every k).</summary>
    public static double[][] SimilarityMatrix(IReadOnlyList<SparseVector> points, CancellationToken cancellationToken = default)
    {
        var n = points.Count;
        var matrix = new double[n][];
        for (var i = 0; i < n; i++)
        {
            matrix[i] = new double[n];
        }

        var dimension = 0;
        for (var i = 0; i < n; i++)
        {
            if (!points[i].IsZero)
            {
                dimension = Math.Max(dimension, points[i].Indices[^1] + 1);
            }
        }

        // Row i of the upper triangle is its own piece of work and every cell is written once, by one thread: the same numbers as a loop gives.
        // Point i is laid out densely once and the points after it are multiplied with it: the sum over the indices of the other point, in order,
        // equals the merge of the two sparse vectors (the terms that are not in both are zero products, which change no sum).
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Row(int i, double[] layout)
        {
            matrix[i][i] = 1.0;
            points[i].AddTo(layout);
            for (var j = i + 1; j < n; j++)
            {
                var similarity = points[j].Dot(layout);
                matrix[i][j] = similarity;
                matrix[j][i] = similarity;
            }

            Array.Clear(layout);
        }

        if (n >= ParallelFrom)
        {
            Parallel.For(
                0,
                n,
                new ParallelOptions { CancellationToken = cancellationToken },
                () => new double[dimension],
                (i, _, layout) =>
                {
                    Row(i, layout);
                    return layout;
                },
                _ => { });
        }
        else
        {
            var layout = new double[dimension];
            for (var i = 0; i < n; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Row(i, layout);
            }
        }

        return matrix;
    }

    /// <summary>
    /// <c>σ = (b − a) / max(a, b)</c> per point: <c>a</c> is the mean distance to the others of its cluster, <c>b</c> the smallest mean distance
    /// to another cluster. A point alone in its cluster has σ = 0, as does a point with <c>a = b = 0</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static double Mean(double[][] similarity, int[] labels, int k, CancellationToken cancellationToken = default)
    {
        var n = labels.Length;
        if (n == 0 || k < 2)
        {
            return 0.0;
        }

        var sizes = new int[k];
        foreach (var label in labels)
        {
            sizes[label]++;
        }

        var sums = new double[k];
        var total = 0.0;
        for (var i = 0; i < n; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sizes[labels[i]] <= 1)
            {
                continue;
            }

            Array.Clear(sums);
            for (var j = 0; j < n; j++)
            {
                if (j != i)
                {
                    sums[labels[j]] += 1.0 - similarity[i][j];
                }
            }

            var own = labels[i];
            var a = sums[own] / (sizes[own] - 1);
            var b = double.PositiveInfinity;
            for (var c = 0; c < k; c++)
            {
                if (c != own && sizes[c] > 0)
                {
                    b = Math.Min(b, sums[c] / sizes[c]);
                }
            }

            var scale = Math.Max(a, b);
            if (!double.IsInfinity(b) && scale > 0.0)
            {
                total += (b - a) / scale;
            }
        }

        return total / n;
    }
}
