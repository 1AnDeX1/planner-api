using System.Globalization;
using System.Text.Json;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>One scenario of <c>tests/fixtures/simple/simple_cases.json</c>, translated to the domain's types.</summary>
public sealed class SimpleEngineCase
{
    public required string Name { get; init; }

    public required ForecastRequest Request { get; init; }

    public required HistorySnapshot History { get; init; }

    public required ForecastParameters Parameters { get; init; }

    public required SimpleEngineSettings Settings { get; init; }

    public required JsonElement Expected { get; init; }

    /// <summary>The key of each history issue, by the id the test gave it.</summary>
    public required IReadOnlyDictionary<Guid, string> KeyById { get; init; }
}

/// <summary>Reads the reference scenarios. The fixture is copied next to the test assembly (see the project file).</summary>
public static class SimpleEngineCases
{
    public const int ExpectedCaseCount = 21;

    private static readonly Lazy<IReadOnlyList<SimpleEngineCase>> AllCases = new(Load);

    public static IReadOnlyList<SimpleEngineCase> All => AllCases.Value;

    public static IReadOnlyList<string> Names => [.. All.Select(c => c.Name)];

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Names)
        {
            data.Add(name);
        }

        return data;
    }

    public static SimpleEngineCase Get(string name) => All.Single(c => c.Name == name);

    private static List<SimpleEngineCase> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "simple_cases.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.GetProperty("cases").EnumerateArray().Select(c => Build(c.Clone()))];
    }

    private static SimpleEngineCase Build(JsonElement json)
    {
        // The test gives every key an id of its own; ids are only labels, so any distinct values do.
        var idByKey = new Dictionary<string, Guid>(StringComparer.Ordinal);
        Guid IdOf(string key)
        {
            if (!idByKey.TryGetValue(key, out var id))
            {
                id = new Guid(idByKey.Count + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]);
                idByKey[key] = id;
            }

            return id;
        }

        var history = json.GetProperty("history").EnumerateArray().Select(h => new HistoricalIssue(
            IdOf(h.GetProperty("key").GetString()!),
            h.GetProperty("key").GetString()!,
            NullableString(h, "issueType"),
            StringSet(h.GetProperty("labels")),
            StringSet(h.GetProperty("components")),
            NullableInt(h, "complexity"),
            StringSet(h.GetProperty("tokens")),
            Time(h.GetProperty("completedAt").GetString()!),
            h.GetProperty("activeMinutes").GetInt32(),
            NullableInt(h, "originalEstimateMinutes"))).ToList();

        var r = json.GetProperty("request");
        var request = new ForecastRequest(
            NullableString(r, "issueType"),
            StringSet(r.GetProperty("components")),
            StringSet(r.GetProperty("labels")),
            NullableInt(r, "complexity"),
            StringSet(r.GetProperty("tokens")),
            NullableInt(r, "userEstimateMinutes"),
            Time(r.GetProperty("asOf").GetString()!),
            r.GetProperty("excluded").EnumerateArray().Select(k => IdOf(k.GetString()!)).ToHashSet(),
            r.GetProperty("hints").EnumerateObject().ToDictionary(
                p => IdOf(p.Name),
                p => Enum.Parse<WeightHint>(p.Value.GetString()!, ignoreCase: true)),
            r.GetProperty("forced").EnumerateArray().Select(k => IdOf(k.GetString()!)).ToHashSet());

        var p = json.GetProperty("parameters");
        var omega = p.GetProperty("omega");
        var parameters = ForecastParameters.Default with
        {
            K = p.GetProperty("k").GetInt32(),
            NMin = p.GetProperty("nMin").GetInt32(),
            WMax = p.GetProperty("wMax").GetInt32(),
            Omega = new Omega(
                omega.GetProperty("type").GetDouble(),
                omega.GetProperty("labels").GetDouble(),
                omega.GetProperty("components").GetDouble(),
                omega.GetProperty("complexity").GetDouble(),
                omega.GetProperty("text").GetDouble()),
            RiskMediumFrom = p.GetProperty("riskMediumFrom").GetDouble(),
            RiskHighFrom = p.GetProperty("riskHighFrom").GetDouble(),
        };

        var s = json.GetProperty("settings");
        var settings = new SimpleEngineSettings(
            s.GetProperty("minWeight").GetDouble(),
            s.GetProperty("highNEff").GetDouble(),
            s.GetProperty("highMeanSimilarity").GetDouble(),
            s.GetProperty("mediumNEff").GetDouble(),
            s.GetProperty("mediumMeanSimilarity").GetDouble());

        return new SimpleEngineCase
        {
            Name = json.GetProperty("name").GetString()!,
            Request = request,
            History = new HistorySnapshot(Guid.Empty, 1, history),
            Parameters = parameters,
            Settings = settings,
            Expected = json.GetProperty("expected").Clone(),
            KeyById = idByKey.ToDictionary(pair => pair.Value, pair => pair.Key),
        };
    }

    private static DateTimeOffset Time(string text)
        => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static HashSet<string> StringSet(JsonElement array)
        => new(array.EnumerateArray().Select(e => e.GetString()!), StringComparer.Ordinal);

    private static string? NullableString(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static int? NullableInt(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;
}
