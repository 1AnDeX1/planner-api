using Planner.Domain.Issues;
using static Planner.Domain.UnitTests.Builders.IssueBuilder;

namespace Planner.Domain.UnitTests.Issues;

public class PrimaryPersonResolverTests
{
    private static readonly DateTimeOffset Done = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly ISet<Guid> NoBots = new HashSet<Guid>();

    [Fact]
    public void Resolve_NoChanges_IsTheInitialAssignee()
        => PrimaryPersonResolver.Resolve(Alice, [], Done, NoBots).ShouldBe(Alice);

    [Fact]
    public void Resolve_TheAssigneeAtCompletion_IsTheLastChangeBeforeIt()
    {
        var changes = new[] { new AssigneeChange(Done.AddDays(-5), Bob), new AssigneeChange(Done.AddDays(-2), Alice) };

        PrimaryPersonResolver.Resolve(Robot, changes, Done, NoBots).ShouldBe(Alice);
    }

    [Fact]
    public void Resolve_ChangesInAnyOrder_AreAppliedInTime()
    {
        var changes = new[] { new AssigneeChange(Done.AddDays(-2), Alice), new AssigneeChange(Done.AddDays(-5), Bob) };

        PrimaryPersonResolver.Resolve(null, changes, Done, NoBots).ShouldBe(Alice);
    }

    [Fact]
    public void Resolve_AChangeAfterCompletion_IsIgnored()
    {
        var changes = new[] { new AssigneeChange(Done.AddDays(1), Bob) };

        PrimaryPersonResolver.Resolve(Alice, changes, Done, NoBots).ShouldBe(Alice);
    }

    [Fact]
    public void Resolve_UnassignedAtCompletion_IsNull()
    {
        var changes = new[] { new AssigneeChange(Done.AddDays(-1), null) };

        PrimaryPersonResolver.Resolve(Alice, changes, Done, NoBots).ShouldBeNull();
    }

    [Fact]
    public void Resolve_ABot_IsNeverChosen()
        => PrimaryPersonResolver.Resolve(Robot, [], Done, new HashSet<Guid> { Robot }).ShouldBeNull();
}
