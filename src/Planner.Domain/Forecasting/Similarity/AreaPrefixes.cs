namespace Planner.Domain.Forecasting.Similarity;

/// <summary>
/// The area of an issue as a set of path prefixes: <c>A\B\C</c> becomes {<c>A</c>, <c>A\B</c>, <c>A\B\C</c>}. Two issues of the same branch
/// share the prefixes of the common part, so the cosine of the sets grows with the depth of the shared path. A flat Jira component has
/// one prefix. The separator is a backslash (the Area Path of Azure DevOps); the case is the caller's business (components are normalized).
/// </summary>
public static class AreaPrefixes
{
    public const char Separator = '\\';

    public static IReadOnlySet<string> Of(IEnumerable<string> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);

        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var area in areas)
        {
            if (string.IsNullOrWhiteSpace(area))
            {
                continue;
            }

            var current = string.Empty;
            foreach (var segment in area.Split(Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                current = current.Length == 0 ? segment : current + Separator + segment;
                prefixes.Add(current);
            }
        }

        return prefixes;
    }
}
