namespace Planner.Application.Common;

/// <summary>Result type for commands that return nothing.</summary>
public sealed record Unit
{
    public static readonly Unit Value = new();
}
