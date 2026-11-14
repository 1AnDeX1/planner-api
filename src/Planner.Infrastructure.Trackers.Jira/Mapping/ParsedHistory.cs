namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>One followed item of an edit, as Jira reported it (texts raw, nothing about people).</summary>
internal sealed record ParsedItem(JiraFieldKind Kind, string FieldId, string? From, string? FromText, string? To, string? ToText);

/// <summary>One edit of an issue with the followed items only; <c>At</c> is UTC.</summary>
internal sealed record ParsedHistory(DateTimeOffset At, string? Id, string? AuthorId, IReadOnlyList<ParsedItem> Items);

/// <summary>Set operations on the lists of the creation snapshot (labels and components): names compared without regard to case.</summary>
internal static class NameSets
{
    public static SortedSet<string> Of(IEnumerable<string> names)
        => new(names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);

    /// <summary>Jira writes the labels of a history item as one text, separated by blanks.</summary>
    public static SortedSet<string> OfLabels(string? text)
        => Of((text ?? string.Empty).Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));

    public static string Join(IEnumerable<string> names) => string.Join(',', names);

    public static bool SameSet(IEnumerable<string> left, IEnumerable<string> right) => Of(left).SetEquals(Of(right));

    /// <summary>An item of <c>Component</c> adds the component of <c>toString</c> and removes the one of <c>fromString</c>.</summary>
    public static void UndoComponent(ISet<string> set, ParsedItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.ToText))
        {
            set.Remove(item.ToText.Trim());
        }

        if (!string.IsNullOrWhiteSpace(item.FromText))
        {
            set.Add(item.FromText.Trim());
        }
    }

    public static void RedoComponent(ISet<string> set, ParsedItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.FromText))
        {
            set.Remove(item.FromText.Trim());
        }

        if (!string.IsNullOrWhiteSpace(item.ToText))
        {
            set.Add(item.ToText.Trim());
        }
    }
}
