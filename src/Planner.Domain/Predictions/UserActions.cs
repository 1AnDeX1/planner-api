using Planner.Domain.Common;

namespace Planner.Domain.Predictions;

/// <summary>
/// One analog the author left out: why and, if they wrote it, a note. The note is private to the author and never reaches the audit log or a
/// log line (<c>ToString</c> leaves it out).
/// </summary>
public sealed record UserExclusion(Guid IssueId, ExclusionReason? Reason, string? Note)
{
    /// <summary>
    /// The note an exclusion gets when it is sent again over a <paramref name="stored"/> one: nothing sent (null) keeps the stored note, a text
    /// replaces it, an empty text removes it.
    /// </summary>
    public static string? NoteAfter(string? sent, string? stored)
        => sent switch
        {
            null => stored,
            "" => null,
            _ => sent,
        };

    public override string ToString() => $"{nameof(UserExclusion)} {{ IssueId = {IssueId}, Reason = {Reason} }}";
}

/// <summary>
/// What the author did to the analogs of a forecast: the issues left out and the issues added by hand. It is <b>state of the forecast</b> and
/// the only source of truth about these actions (docs/DATABASE.md, 4.11, <c>user_actions</c>; ADR 0019): it is kept through refusals and
/// recalculations, while the flags of the stored analogs are derived from it and from the result of the engine. "My estimate", the third action,
/// is <see cref="Prediction.UserEstimateMinutes"/>. Immutable; equality is by value, and the order of the lists is part of it.
/// </summary>
public sealed class UserActions : ValueObject
{
    public static UserActions None { get; } = new([], []);

    public UserActions(IEnumerable<UserExclusion> excluded, IEnumerable<Guid> forced)
    {
        Guard.NotNull(excluded);
        Guard.NotNull(forced);

        Excluded = [.. excluded];
        Forced = [.. forced];

        Guard.Against(Excluded.Select(item => item.IssueId).Distinct().Count() != Excluded.Count, "An issue is excluded once.");
        Guard.Against(Forced.Distinct().Count() != Forced.Count, "An issue is added once.");
    }

    public IReadOnlyList<UserExclusion> Excluded { get; }

    public IReadOnlyList<Guid> Forced { get; }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        // The count keeps the end of one list apart from the start of the other.
        yield return Excluded.Count;
        foreach (var item in Excluded)
        {
            yield return item;
        }

        foreach (var id in Forced)
        {
            yield return id;
        }
    }
}
