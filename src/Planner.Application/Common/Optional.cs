namespace Planner.Application.Common;

/// <summary>
/// A member of a request that may be left out, which is not the same as being sent as null: <c>default</c> is "not sent" (keep what is stored),
/// <see cref="Optional.Of{T}"/> is "sent", whatever the value (replace what is stored).
/// </summary>
public readonly record struct Optional<T>
{
    private readonly T _value;

    internal Optional(T value)
    {
        _value = value;
        IsSet = true;
    }

    public bool IsSet { get; }

    /// <summary>The value that was sent; the default of the type when nothing was (check <see cref="IsSet"/>).</summary>
    public T? Value => IsSet ? _value : default;

    /// <summary>The value that was sent, or <paramref name="stored"/>.</summary>
    public T Or(T stored) => IsSet ? _value : stored;

    // The value may be private text; it stays out of every log line.
    public override string ToString() => IsSet ? "Optional (set)" : "Optional (not set)";
}

public static class Optional
{
    public static Optional<T> Of<T>(T value) => new(value);
}
