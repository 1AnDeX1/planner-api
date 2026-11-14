using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Contract;

/// <summary>
/// The OpenAPI document as the application serves it, in a canonical form (every object's properties in alphabetical order, so that the
/// order in which the framework happens to emit them never matters), and what the contract tests read from it.
/// </summary>
internal static class OpenApiContract
{
    public const string UpdateVariable = "UPDATE_SNAPSHOT";

    private static readonly Lazy<Task<JsonObject>> Generated = new(GenerateAsync);

    public static string SnapshotPath { get; } = Path.Combine(RepositoryPaths.TestProject, "Snapshots", "planner.v1.snapshot.json");

    public static bool UpdateRequested => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>The document, without the endpoints that exist only in the test host (<c>TestErrorsController</c>).</summary>
    public static Task<JsonObject> DocumentAsync() => Generated.Value;

    public static async Task<string> CanonicalTextAsync() => ToText(await DocumentAsync());

    public static string ToText(JsonNode document)
        => Sort(document.DeepClone()).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";

    private static async Task<JsonObject> GenerateAsync()
    {
        await using var factory = new PlannerApiFactory();
        var text = await factory.CreateClient().GetStringAsync("/openapi/planner.v1.json");
        var document = JsonNode.Parse(text)!.AsObject();

        var paths = document["paths"]!.AsObject();
        foreach (var path in paths.Select(entry => entry.Key).Where(key => key.StartsWith("/api/v1/test-errors", StringComparison.Ordinal)).ToList())
        {
            paths.Remove(path);
        }

        // What only the test controller brings with it: its schemas and its tag. The address list is built from the request that fetched the
        // document (the build step has none), so it is not part of the contract either.
        var schemas = document["components"]!["schemas"]!.AsObject();
        schemas.Remove("TestBody");
        schemas.Remove("ErrorType");
        var tags = document["tags"]!.AsArray();
        foreach (var tag in tags.Where(tag => tag!["name"]!.GetValue<string>() == "TestErrors").ToList())
        {
            tags.Remove(tag);
        }

        document.Remove("servers");
        return document;
    }

    private static JsonNode Sort(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                var sorted = new JsonObject();
                foreach (var entry in obj.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList())
                {
                    obj.Remove(entry.Key);
                    sorted[entry.Key] = entry.Value is null ? null : Sort(entry.Value);
                }

                return sorted;
            case JsonArray array:
                var items = array.ToList();
                array.Clear();
                foreach (var item in items)
                {
                    array.Add(item is null ? null : Sort(item));
                }

                return array;
            default:
                return node;
        }
    }

    public sealed record Operation(string Method, string Path, JsonObject Body)
    {
        public string Id => Body["operationId"]!.GetValue<string>();

        public IEnumerable<string> ResponseCodes => Body["responses"]!.AsObject().Select(entry => entry.Key);

        public bool Has(string status) => Body["responses"]!.AsObject().ContainsKey(status);

        public bool IsSecured => Body["security"] is JsonArray { Count: > 0 };

        public bool HasRequestBody => Body["requestBody"] is not null;
    }

    public static IReadOnlyList<Operation> Operations(JsonObject document)
        => [.. document["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject().Select(method => new Operation(method.Key, path.Key, method.Value!.AsObject())))];

    public static JsonNode? Resolve(JsonObject document, string reference)
    {
        const string prefix = "#/components/schemas/";
        return reference.StartsWith(prefix, StringComparison.Ordinal) ? document["components"]!["schemas"]![reference[prefix.Length..]] : null;
    }

    /// <summary>Every property name that can appear in the schema or in a schema it reaches.</summary>
    public static IReadOnlySet<string> PropertyNamesReachableFrom(JsonObject document, JsonNode? start)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Visit(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj["$ref"] is JsonValue reference && reference.GetValue<string>() is { } target && seen.Add(target))
                    {
                        Visit(Resolve(document, target));
                    }

                    if (obj["properties"] is JsonObject properties)
                    {
                        foreach (var property in properties)
                        {
                            names.Add(property.Key);
                            Visit(property.Value);
                        }
                    }

                    foreach (var key in new[] { "items", "additionalProperties", "allOf", "anyOf", "oneOf" })
                    {
                        Visit(obj[key]);
                    }

                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        Visit(item);
                    }

                    break;
            }
        }

        Visit(start);
        return names;
    }

    /// <summary>Every enum value of every schema, wherever it is (a nullable enum lists null, which is not a value).</summary>
    public static IEnumerable<(string Schema, string Value)> EnumValues(JsonObject document)
    {
        var results = new List<(string, string)>();

        void Visit(string name, JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj["enum"] is JsonArray values)
                    {
                        results.AddRange(values.Where(value => value is not null && value.GetValueKind() == JsonValueKind.String).Select(value => (name, value!.GetValue<string>())));
                    }

                    foreach (var child in obj)
                    {
                        Visit(name, child.Value);
                    }

                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        Visit(name, item);
                    }

                    break;
            }
        }

        foreach (var schema in document["components"]!["schemas"]!.AsObject())
        {
            Visit(schema.Key, schema.Value);
        }

        foreach (var path in document["paths"]!.AsObject())
        {
            Visit(path.Key, path.Value);
        }

        return results;
    }
}
