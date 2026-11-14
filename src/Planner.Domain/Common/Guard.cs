using System.Collections;
using System.Runtime.CompilerServices;

namespace Planner.Domain.Common;

/// <summary>Precondition checks that throw <see cref="DomainException"/>.</summary>
public static class Guard
{
    public static T NotNull<T>(T? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : class
        => value ?? throw new DomainException($"'{name}' must not be null.");

    public static string NotEmpty(string? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        => string.IsNullOrWhiteSpace(value) ? throw new DomainException($"'{name}' must not be empty.") : value;

    public static Guid NotEmpty(Guid value, [CallerArgumentExpression(nameof(value))] string? name = null)
        => value == Guid.Empty ? throw new DomainException($"'{name}' must not be an empty id.") : value;

    public static TCollection NotEmpty<TCollection>(TCollection? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        where TCollection : class, IEnumerable
    {
        if (value is null || !value.GetEnumerator().MoveNext())
        {
            throw new DomainException($"'{name}' must not be empty.");
        }

        return value;
    }

    public static T InRange<T>(T value, T min, T max, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
        {
            throw new DomainException($"'{name}' must be between {min} and {max}, but was {value}.");
        }

        return value;
    }

    /// <summary>Throws when <paramref name="violated"/> is true. Reads as "guard against this condition".</summary>
    public static void Against(bool violated, string message)
    {
        if (violated)
        {
            throw new DomainException(message);
        }
    }
}
