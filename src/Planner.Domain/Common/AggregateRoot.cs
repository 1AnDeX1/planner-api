namespace Planner.Domain.Common;

/// <summary>Marks the root of an aggregate: the only entity repositories load and save.</summary>
public abstract class AggregateRoot : Entity
{
    protected AggregateRoot(Guid id) : base(id)
    {
    }

    /// <summary>For ORM materialization only.</summary>
    protected AggregateRoot()
    {
    }
}
