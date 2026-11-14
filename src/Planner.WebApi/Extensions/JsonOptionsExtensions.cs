using System.Text.Json;
using System.Text.Json.Serialization;
using Planner.WebApi.Contracts.Json;

namespace Planner.WebApi.Extensions;

public static class JsonOptionsExtensions
{
    /// <summary>
    /// API JSON conventions: camelCase names, enums as camelCase strings, UTC ISO-8601 dates,
    /// nulls written explicitly (never omitted).
    /// </summary>
    public static JsonSerializerOptions ConfigureApiDefaults(this JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        // ASP.NET defaults accept numbers written as strings; the contract says numbers are numbers.
        options.NumberHandling = JsonNumberHandling.Strict;
        options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new UtcDateTimeOffsetConverter());
        return options;
    }
}
