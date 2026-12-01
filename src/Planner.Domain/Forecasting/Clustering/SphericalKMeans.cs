using System.Runtime.CompilerServices;

namespace Planner.Domain.Forecasting.Clustering;

/// <summary>
/// The result of one run. <see cref="Objective"/> is <c>J = Σ (1 − z·μ)</c>; <see cref="ObjectiveTrace"/> is <c>J</c> after every update of
/// the centres (the test hook: it never grows).
/// </summary>
public sealed record KMeansResult(
    int[] Assignments,
    SparseVector[] Centers,
    double Objective,
    int Iterations,
    IReadOnlyList<double> ObjectiveTrace);

/// <summary>
/// Spherical k-means on unit vectors: similarity is the cosine, a centre is the normalized sum of its cluster. The seeds come from
/// k-means++ in its cosine form (the first by the generator, the next with probability proportional to <c>(1 − max cos)²</c>).
/// Fully determined by the seed and the order of the points; a long list of points is split between threads in the assignment step, which changes no number.
/// </summary>
public static class SphericalKMeans
{
    public const int DefaultMaxIterations = 50;

    /// <summary>From this many points the assignment is split between threads (the runs on a sample of 1000 stay on the thread that runs them).</summary>
    private const int ParallelFrom = 4096;

    /// <summary>The points handled together against one centre at a time (their data and one centre stay in the cache).</summary>
    private const int BlockSize = 1024;

    /// <param name="points">Unit vectors, none of them zero.</param>
    /// <param name="dimension">One more than the largest index of any vector.</param>
    public static KMeansResult Run(
        IReadOnlyList<SparseVector> points,
        int dimension,
        int k,
        DeterministicRandom random,
        int maxIterations = DefaultMaxIterations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(random);
        if (k < 1 || k > points.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(k), "k must be between 1 and the number of points.");
        }

        var n = points.Count;
        var centers = SeedCenters(points, dimension, k, random, cancellationToken);
        var assignments = new int[n];
        Array.Fill(assignments, -1);
        var similarities = new double[n];
        var trace = new List<double>();
        var iterations = 0;

        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = Assign(points, centers, assignments, similarities, cancellationToken);
            if (!changed)
            {
                break;
            }

            iterations++;
            ReinitializeEmpty(assignments, similarities, k);
            RecomputeCenters(points, dimension, assignments, centers);
            trace.Add(Objective(points, centers, assignments));
        }

        var final = Objective(points, centers, assignments);
        return new KMeansResult(assignments, [.. centers.Select(SparseVector.FromDense)], final, iterations, trace);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double[][] SeedCenters(
        IReadOnlyList<SparseVector> points, int dimension, int k, DeterministicRandom random, CancellationToken cancellationToken)
    {
        var array = points as SparseVector[] ?? [.. points];
        var n = array.Length;
        var chosen = new List<int> { random.NextInt(n) };
        var nearest = new double[n];
        var weights = new double[n];
        var layout = new double[dimension];

        // The cosine of every point to a new seed (laid out densely once) is its own piece of work: long lists are split between threads.
        // What goes in nearest[i] depends on the point i and the seed only, so the numbers are those of a loop; the draws below stay in order.
        void Raise(int seed, bool first)
        {
            cancellationToken.ThrowIfCancellationRequested();
            array[seed].AddTo(layout);
            if (n >= ParallelFrom)
            {
                Parallel.For(0, (n + BlockSize - 1) / BlockSize, new ParallelOptions { CancellationToken = cancellationToken }, block =>
                {
                    var to = Math.Min(n, (block + 1) * BlockSize);
                    for (var i = block * BlockSize; i < to; i++)
                    {
                        nearest[i] = first ? array[i].Dot(layout) : Math.Max(nearest[i], array[i].Dot(layout));
                    }
                });
            }
            else
            {
                for (var i = 0; i < n; i++)
                {
                    nearest[i] = first ? array[i].Dot(layout) : Math.Max(nearest[i], array[i].Dot(layout));
                }
            }

            Array.Clear(layout);
        }

        Raise(chosen[0], first: true);

        while (chosen.Count < k)
        {
            var total = 0.0;
            for (var i = 0; i < n; i++)
            {
                var gap = Math.Max(0.0, 1.0 - nearest[i]);
                weights[i] = gap * gap;
                total += weights[i];
            }

            int next;
            if (total <= 0.0)
            {
                // Every point is a copy of a seed: the first point that is not a seed yet.
                next = Enumerable.Range(0, n).First(i => !chosen.Contains(i));
            }
            else
            {
                var target = random.NextDouble() * total;
                var cumulative = 0.0;
                next = -1;
                for (var i = 0; i < n; i++)
                {
                    cumulative += weights[i];
                    if (weights[i] > 0.0 && cumulative > target)
                    {
                        next = i;
                        break;
                    }
                }

                if (next < 0)
                {
                    // Rounding left the target at the very end: the last point that could be drawn.
                    next = Enumerable.Range(0, n).Last(i => weights[i] > 0.0);
                }
            }

            chosen.Add(next);
            Raise(next, first: false);
        }

        var centers = new double[k][];
        for (var c = 0; c < k; c++)
        {
            centers[c] = new double[dimension];
            array[chosen[c]].AddTo(centers[c]);
        }

        return centers;
    }

    // Each point goes to the centre with the largest cosine; on a tie the smaller index wins. A point is decided from itself and the centres
    // only. The work is cut into blocks of points (a long list is split between threads), and inside a block the centres are taken one after the
    // other, each against all the points of the block: a centre stays in the processor's cache while the points go by, instead of every point
    // walking through all the centres. For one point the centres are still compared in the order of their numbers with a strict "larger", and
    // every similarity is the same dot product, so what each point gets is the same as in the plain loop over points.
    private static bool Assign(
        IReadOnlyList<SparseVector> points, double[][] centers, int[] assignments, double[] similarities, CancellationToken cancellationToken)
    {
        var array = points as SparseVector[] ?? [.. points];
        var previous = (int[])assignments.Clone();
        var blocks = (array.Length + BlockSize - 1) / BlockSize;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Block(int block)
        {
            var from = block * BlockSize;
            var to = Math.Min(array.Length, from + BlockSize);

            var first = centers[0];
            for (var i = from; i < to; i++)
            {
                assignments[i] = 0;
                similarities[i] = array[i].Dot(first);
            }

            for (var c = 1; c < centers.Length; c++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var center = centers[c];
                for (var i = from; i < to; i++)
                {
                    var similarity = array[i].Dot(center);
                    if (similarity > similarities[i])
                    {
                        assignments[i] = c;
                        similarities[i] = similarity;
                    }
                }
            }
        }

        if (array.Length >= ParallelFrom)
        {
            Parallel.For(0, blocks, new ParallelOptions { CancellationToken = cancellationToken }, Block);
        }
        else
        {
            for (var block = 0; block < blocks; block++)
            {
                Block(block);
            }
        }

        for (var i = 0; i < assignments.Length; i++)
        {
            if (assignments[i] != previous[i])
            {
                return true;
            }
        }

        return false;
    }

    // An empty cluster takes the point that is the farthest from its own centre (among the clusters with more than one point).
    private static void ReinitializeEmpty(int[] assignments, double[] similarities, int k)
    {
        var counts = new int[k];
        foreach (var cluster in assignments)
        {
            counts[cluster]++;
        }

        for (var cluster = 0; cluster < k; cluster++)
        {
            if (counts[cluster] != 0)
            {
                continue;
            }

            var farthest = -1;
            for (var i = 0; i < assignments.Length; i++)
            {
                if (counts[assignments[i]] > 1 && (farthest < 0 || similarities[i] < similarities[farthest]))
                {
                    farthest = i;
                }
            }

            counts[assignments[farthest]]--;
            assignments[farthest] = cluster;
            counts[cluster]++;
            similarities[farthest] = 1.0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RecomputeCenters(IReadOnlyList<SparseVector> points, int dimension, int[] assignments, double[][] centers)
    {
        foreach (var center in centers)
        {
            Array.Clear(center);
        }

        for (var i = 0; i < points.Count; i++)
        {
            points[i].AddTo(centers[assignments[i]]);
        }

        foreach (var center in centers)
        {
            var sum = 0.0;
            for (var d = 0; d < dimension; d++)
            {
                sum += center[d] * center[d];
            }

            var norm = Math.Sqrt(sum);
            if (norm > 0.0)
            {
                for (var d = 0; d < dimension; d++)
                {
                    center[d] /= norm;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Objective(IReadOnlyList<SparseVector> points, double[][] centers, int[] assignments)
    {
        var total = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            total += 1.0 - points[i].Dot(centers[assignments[i]]);
        }

        return total;
    }
}
