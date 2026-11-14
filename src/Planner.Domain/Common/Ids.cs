namespace Planner.Domain.Common;

/// <summary>Identifier factory. All entity ids are UUID v7 (time-ordered, index-friendly).</summary>
public static class Ids
{
    public static Guid New() => Guid.CreateVersion7();
}
