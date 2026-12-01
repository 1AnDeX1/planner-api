using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Planner.Domain.Predictions;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Json;

// prediction.user_actions (docs/DATABASE.md, 4.11): { "excluded": [{ "issueId", "reason", "note" }], "forced": [issueId, ...] }. The reason
// is spelled as in the database (snake_case), like prediction_analog.exclusion_reason, which migration P17a copied it from.

internal sealed record UserExclusionJson(Guid IssueId, string? Reason, string? Note);

internal sealed record UserActionsJson(IReadOnlyList<UserExclusionJson>? Excluded, IReadOnlyList<Guid>? Forced)
{
    public static UserActionsJson From(UserActions actions) => new(
        [.. actions.Excluded.Select(item => new UserExclusionJson(
            item.IssueId,
            item.Reason is { } reason ? DatabaseEnums.ToDatabase(reason) : null,
            item.Note))],
        actions.Forced);

    // A part that is missing reads as empty: the CHECK of the column asks for an object only.
    public UserActions ToDomain() => new(
        (Excluded ?? []).Select(item => new UserExclusion(
            item.IssueId,
            item.Reason is null ? null : DatabaseEnums.FromDatabase<ExclusionReason>(item.Reason),
            item.Note)),
        Forced ?? []);
}

internal static class UserActionsJsonColumn
{
    private static readonly ValueConverter<UserActions, string> Converter = new(
        value => JsonColumn.Serialize(UserActionsJson.From(value)),
        json => JsonColumn.Deserialize<UserActionsJson>(json).ToDomain());

    public static PropertyBuilder<UserActions> HasUserActionsColumn(this PropertyBuilder<UserActions> property)
        => property
            .HasConversion(
                Converter,
                // Immutable and equal by value, so the snapshot is the instance itself.
                new ValueComparer<UserActions>((left, right) => Equals(left, right), value => value.GetHashCode(), value => value))
            .HasColumnType("jsonb");
}
