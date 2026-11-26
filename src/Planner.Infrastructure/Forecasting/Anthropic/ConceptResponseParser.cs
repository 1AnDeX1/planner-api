using System.Text.Json;
using Planner.Domain.Text;

namespace Planner.Infrastructure.Forecasting.Anthropic;

/// <summary>
/// Reads the answer of the model: a JSON array of <c>{"id", "concepts"}</c>. Tolerant of what models do around JSON (a code fence, a sentence
/// before or after it) and of what they get wrong (an element without an id, a concept that is not text); every concept is normalized by
/// <see cref="ConceptNormalizer"/>. A pure function: it never sees the key and logs nothing.
/// </summary>
public static class ConceptResponseParser
{
    /// <summary>
    /// The concepts by task id, or <c>null</c> when the text holds no JSON array of objects at all. An element without an id, or whose id the
    /// caller did not ask for, is left out; an element with no usable concepts gives an empty list (the model looked and found none).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // Models wrap the array in a code fence or a sentence, and the sentence may have brackets of its own: the first '[' from which a whole
        // array of objects can be read is the one (at most a few are tried).
        var attempts = 0;
        for (var start = text.IndexOf('[', StringComparison.Ordinal); start >= 0 && attempts < MaxCandidates; start = text.IndexOf('[', start + 1))
        {
            attempts++;
            if (TryReadArray(text.AsSpan(start)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private const int MaxCandidates = 20;

    private static Dictionary<string, IReadOnlyList<string>>? TryReadArray(ReadOnlySpan<char> text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text.ToArray());
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true });

        JsonDocument document;
        try
        {
            // The array and nothing after it: what follows (a closing fence, "Hope this helps!") is never read.
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return null;
            }

            document = JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var objects = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                objects++;
                if (ReadId(element) is not { } id)
                {
                    continue;
                }

                var concepts = new List<string?>();
                if (element.TryGetProperty("concepts", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    concepts.AddRange(list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()));
                }

                result[id] = ConceptNormalizer.NormalizeAll(concepts);
            }

            // An array without a single object is not the answer (it may be a bracket of the sentence around it).
            return objects == 0 ? null : result;
        }
    }

    private static string? ReadId(JsonElement element)
    {
        if (!element.TryGetProperty("id", out var id))
        {
            return null;
        }

        return id.ValueKind switch
        {
            JsonValueKind.String when !string.IsNullOrWhiteSpace(id.GetString()) => id.GetString(),
            JsonValueKind.Number => id.GetRawText(),
            _ => null,
        };
    }
}
