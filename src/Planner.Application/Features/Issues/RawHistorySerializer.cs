using System.Text.Encodings.Web;
using System.Text.Json;
using Planner.Domain.Issues;

namespace Planner.Application.Features.Issues;

/// <summary>
/// The payload format of <c>issue_raw_history</c>: a JSON array of <c>{at, fieldId, field, fromId, from, toId, to, authorPersonId}</c>
/// in camelCase. It lives in Application (not Domain) because it is a storage format used by the import, not domain logic.
/// </summary>
public static class RawHistorySerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        // Text is stored as written; Cyrillic must stay readable in the database.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize(IReadOnlyList<RawChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        return JsonSerializer.Serialize(changes.Select(change => change with { At = change.At.ToUniversalTime() }), Options);
    }

    /// <summary>Reads a payload written by <see cref="Serialize"/> (a recomputation rebuilds story points from it).</summary>
    public static IReadOnlyList<RawChange> Deserialize(string payloadJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        return JsonSerializer.Deserialize<List<RawChange>>(payloadJson, Options) ?? [];
    }
}
