using Planner.Application.Abstractions.Trackers;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// The people of the demo tracker with invented names: the directory that <see cref="FakeTrackerAdapter.FindPersonsAsync"/> searches.
/// The issue data carries only the account ids; the names exist here alone, so that a test can tell that a name never reaches a
/// response or a log.
/// </summary>
public static class Roster
{
    /// <summary>At most this many people answer one search.</summary>
    public const int MaxHits = 20;

    /// <summary>A search shorter than this finds nobody.</summary>
    public const int MinQueryLength = 2;

    public static IReadOnlyList<TrackerPersonHit> People { get; } =
    [
        new("acc-1", "Olena Kovalenko", false),
        new("acc-2", "Taras Bondar", false),
        new("acc-3", "Iryna Melnyk", false),
        new("acc-4", "Andrii Shevchenko", false),
        new("acc-5", "Maryna Tkachenko", false),
        new("acc-6", "Dmytro Lysenko", false),
        new(FakeDatasetSpec.BotAccountId, "Automation", true),
    ];

    public static IReadOnlyList<TrackerPersonHit> Find(string query)
    {
        var text = query.Trim();
        if (text.Length < MinQueryLength)
        {
            return [];
        }

        return
        [
            .. People
                .Where(person => person.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase)
                                 || person.ExternalAccountId.Contains(text, StringComparison.OrdinalIgnoreCase))
                .Take(MaxHits),
        ];
    }
}
