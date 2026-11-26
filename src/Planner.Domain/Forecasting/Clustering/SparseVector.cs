using System.Runtime.CompilerServices;

namespace Planner.Domain.Forecasting.Clustering;

/// <summary>An immutable sparse vector: strictly increasing integer indices with their non-zero values.</summary>
public sealed class SparseVector
{
    private readonly int[] _indices;
    private readonly double[] _values;

    public SparseVector(int[] indices, double[] values)
    {
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(values);
        if (indices.Length != values.Length)
        {
            throw new ArgumentException("Indices and values must have the same length.");
        }

        for (var i = 1; i < indices.Length; i++)
        {
            if (indices[i] <= indices[i - 1])
            {
                throw new ArgumentException("Indices must be strictly increasing.", nameof(indices));
            }
        }

        _indices = indices;
        _values = values;
    }

    public static SparseVector Empty { get; } = new([], []);

    public int Count => _indices.Length;

    public bool IsZero => _indices.Length == 0;

    public ReadOnlySpan<int> Indices => _indices;

    public ReadOnlySpan<double> Values => _values;

    /// <summary>Builds a vector from pairs in any order; zero values are dropped. Duplicate indices are a mistake.</summary>
    public static SparseVector FromPairs(IEnumerable<KeyValuePair<int, double>> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);

        var sorted = pairs.Where(pair => pair.Value != 0.0).OrderBy(pair => pair.Key).ToArray();
        return new SparseVector([.. sorted.Select(pair => pair.Key)], [.. sorted.Select(pair => pair.Value)]);
    }

    public double Norm()
    {
        var sum = 0.0;
        foreach (var value in _values)
        {
            sum += value * value;
        }

        return Math.Sqrt(sum);
    }

    /// <summary>Divided by its length; the zero vector stays zero.</summary>
    public SparseVector Normalized()
    {
        var norm = Norm();
        return norm == 0.0 ? Empty : Scaled(1.0 / norm);
    }

    public SparseVector Scaled(double factor)
    {
        if (factor == 0.0 || IsZero)
        {
            return Empty;
        }

        var values = new double[_values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = _values[i] * factor;
        }

        return new SparseVector(_indices, values);
    }

    public SparseVector Shifted(int offset)
    {
        if (offset == 0 || IsZero)
        {
            return this;
        }

        var indices = new int[_indices.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = _indices[i] + offset;
        }

        return new SparseVector(indices, _values);
    }

    // The loops of the build are hot from the first call: they are compiled optimized at once, not after the runtime has noticed (the cold build).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static double Dot(SparseVector left, SparseVector right)
    {
        var a = left._indices;
        var b = right._indices;
        var i = 0;
        var j = 0;
        var sum = 0.0;

        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                sum += left._values[i] * right._values[j];
                i++;
                j++;
            }
            else if (a[i] < b[j])
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return sum;
    }

    /// <summary>The dot product with a dense vector of at least as many entries as the largest index of this one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public double Dot(double[] dense)
    {
        var sum = 0.0;
        for (var i = 0; i < _indices.Length; i++)
        {
            sum += _values[i] * dense[_indices[i]];
        }

        return sum;
    }

    /// <summary>Adds this vector to a dense accumulator.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AddTo(double[] dense)
    {
        for (var i = 0; i < _indices.Length; i++)
        {
            dense[_indices[i]] += _values[i];
        }
    }

    /// <summary>The vectors laid side by side: blocks whose indices do not overlap and are given in increasing order.</summary>
    public static SparseVector Concatenate(IReadOnlyList<SparseVector> parts)
    {
        var indices = new List<int>();
        var values = new List<double>();
        foreach (var part in parts)
        {
            indices.AddRange(part._indices);
            values.AddRange(part._values);
        }

        return new SparseVector([.. indices], [.. values]);
    }

    /// <summary>A dense vector as a sparse one (zeros dropped).</summary>
    public static SparseVector FromDense(double[] dense)
    {
        var indices = new List<int>();
        var values = new List<double>();
        for (var i = 0; i < dense.Length; i++)
        {
            if (dense[i] != 0.0)
            {
                indices.Add(i);
                values.Add(dense[i]);
            }
        }

        return new SparseVector([.. indices], [.. values]);
    }
}
