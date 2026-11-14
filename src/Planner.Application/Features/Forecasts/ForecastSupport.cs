using System.Text.Json;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>Shared by creating and recalculating: building the request of the engine, and the spellings of enumerations in requests and audit.</summary>
internal static class ForecastSupport
{
    private static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();
    private static readonly IReadOnlyDictionary<Guid, WeightHint> NoHints = new Dictionary<Guid, WeightHint>();

    /// <summary>The request of the engine for a stored input. The features are normalized the way the history's snapshot is.</summary>
    public static ForecastRequest RequestFor(
        PredictionInput input,
        DateTimeOffset asOf,
        IReadOnlySet<Guid>? excluded = null,
        IReadOnlyDictionary<Guid, WeightHint>? hints = null,
        IReadOnlySet<Guid>? forced = null)
        => new(
            FeatureNormalizer.NormalizeType(input.IssueType),
            FeatureNormalizer.NormalizeSet(input.Components),
            FeatureNormalizer.NormalizeSet(input.Labels),
            input.Complexity,
            FeatureNormalizer.DistinctTokens(input.Title, input.Description),
            input.UserEstimateMinutes,
            asOf,
            excluded ?? NoIds,
            hints ?? NoHints,
            forced ?? NoIds);

    /// <summary>A normalized set as the sorted list a forecast stores.</summary>
    public static IReadOnlyList<string> Sorted(IReadOnlySet<string> values)
        => [.. values.Order(StringComparer.Ordinal)];

    /// <summary>The camelCase spelling of an enumeration value, the one the API and the audit log use.</summary>
    public static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>Only the camelCase spelling of the API (<c>otherTechnology</c>, <c>tooOld</c>), exactly; <c>other_technology</c> is not a reason (contract C1).</summary>
    public static bool TryParseReason(string? text, out ExclusionReason reason)
        => TryParseEnum(text, out reason);

    public static bool TryParseHint(string? text, out WeightHint hint)
        => TryParseEnum(text, out hint);

    private static bool TryParseEnum<TEnum>(string? text, out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (string.Equals(Camel(candidate), text, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        return false;
    }
}
