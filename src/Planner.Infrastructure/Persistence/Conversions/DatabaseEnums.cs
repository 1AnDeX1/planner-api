using System.Text;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Conversions;

/// <summary>
/// The database spelling of enum values: <c>snake_case</c> (<c>TeamLead</c> becomes <c>team_lead</c>).
/// The same table feeds the value converter and the generated CHECK constraint, so they cannot drift apart.
/// </summary>
public static class DatabaseEnums
{
    // Words the generic rule would split in a way that differs from docs/DATABASE.md.
    private static readonly Dictionary<(Type, string), string> Spelling = new()
    {
        [(typeof(TrackerType), nameof(TrackerType.AzureDevOps))] = "azure_devops",
        [(typeof(AuthMode), nameof(AuthMode.OAuth))] = "oauth",
        [(typeof(AutoSyncMode), nameof(AutoSyncMode.Every6h))] = "every_6h",
    };

    /// <summary>The database values in the declaration order of the enum.</summary>
    public static IReadOnlyList<string> Values<TEnum>()
        where TEnum : struct, Enum
        => Names<TEnum>.Values;

    public static string ToDatabase<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => Names<TEnum>.ToDatabase[value];

    public static TEnum FromDatabase<TEnum>(string value)
        where TEnum : struct, Enum
        => Names<TEnum>.FromDatabase.TryGetValue(value, out var result)
            ? result
            : throw new InvalidOperationException($"'{value}' is not a valid {typeof(TEnum).Name} value in the database.");

    private static string Convert(Type enumType, string name)
    {
        if (Spelling.TryGetValue((enumType, name), out var special))
        {
            return special;
        }

        var snake = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                snake.Append('_');
            }

            snake.Append(char.ToLowerInvariant(name[i]));
        }

        return snake.ToString();
    }

    private static class Names<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly Dictionary<TEnum, string> ToDatabase =
            Enum.GetValues<TEnum>().ToDictionary(value => value, value => Convert(typeof(TEnum), value.ToString()));

        public static readonly Dictionary<string, TEnum> FromDatabase =
            ToDatabase.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

        public static readonly IReadOnlyList<string> Values =
            Enum.GetValues<TEnum>().Select(value => ToDatabase[value]).ToArray();
    }
}
