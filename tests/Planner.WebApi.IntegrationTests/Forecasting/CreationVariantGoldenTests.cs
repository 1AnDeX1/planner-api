using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// Plan 20, criterion 1: a forecast with <c>confidentInTask = false</c> (and one that does not send the flag at all) is exactly what it was
/// before the plan. The golden file was written by this test on the code before plan 20 (<c>UPDATE_GOLDEN=1</c>) and must never change
/// with it: every number of 40 forecasts on a fresh import of <c>DEMO</c>, the analogs by key and cosine included.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class CreationVariantGoldenTests
{
    private const int Inputs = 40;

    private readonly ForecastFixture _fixture;

    public CreationVariantGoldenTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string GoldenPath => Path.Combine(RepositoryPaths.TestProject, "Forecasting", "Golden", "creation-variant-demo.golden.txt");

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task ForecastsWithoutConfidence_AreTheSameAsBeforePlan20()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "DEMO");
        await world.StartSyncAcceptedAsync("full");

        var inputs = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible)
            .OrderBy(i => i.ExternalKey)
            .Select(i => new
            {
                i.ExternalKey,
                i.Features!.Summary,
                i.Features!.Description,
                i.Features!.IssueType,
                i.Features!.Components,
                i.Features!.Labels,
                i.OriginalEstimateMinutes,
            })
            .ToListAsync(Ct));

        var step = inputs.Count / Inputs;
        var lines = new List<string>();
        for (var n = 0; n < Inputs; n++)
        {
            var input = inputs[n * step];

            // Half of them say nothing about the flag (an old client), half send it as false.
            object body = n % 2 == 0
                ? new { title = input.Summary, description = input.Description, issueType = input.IssueType, components = input.Components, labels = input.Labels, userEstimateMinutes = input.OriginalEstimateMinutes }
                : new { title = input.Summary, description = input.Description, issueType = input.IssueType, components = input.Components, labels = input.Labels, userEstimateMinutes = input.OriginalEstimateMinutes, confidentInTask = false };

            var response = await SyncWorld.SendAsync(world.Client, HttpMethod.Post, $"/api/v1/projects/{world.ProjectId}/forecasts", world.Token, body);
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
            using var json = await response.ReadJsonAsync();
            lines.Add(Describe(input.ExternalKey, json.RootElement));
        }

        var actual = string.Join('\n', lines) + "\n";
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
            await File.WriteAllTextAsync(GoldenPath, actual, Ct);
            return;
        }

        var expected = (await File.ReadAllTextAsync(GoldenPath, Ct)).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var got = actual.Split('\n');
        for (var i = 0; i < Math.Max(expected.Length, got.Length); i++)
        {
            (i < got.Length ? got[i] : "<missing>").ShouldBe(i < expected.Length ? expected[i] : "<missing>", $"forecast line {i + 1}");
        }
    }

    // Every number of the answer that the method decides; ids and moments change with every import and are left out.
    internal static string Describe(string key, JsonElement root)
    {
        var text = new StringBuilder();
        text.Append(key).Append(" status=").Append(root.GetProperty("status").GetString());
        foreach (var name in new[] { "p15Minutes", "p50Minutes", "p85Minutes", "confidence", "analogCount" })
        {
            text.Append(' ').Append(name).Append('=').Append(Raw(root, name));
        }

        text.Append(" risk=").Append(Raw(root, "risk"));
        text.Append(" cluster=").Append(Raw(root, "cluster"));
        text.Append(" textMode=").Append(Raw(root, "textMode"));
        text.Append(" model=").Append(Raw(root, "model"));
        text.Append(" analogSources=").Append(Raw(root, "analogSources"));
        if (root.TryGetProperty("abstain", out var abstain) && abstain.ValueKind == JsonValueKind.Object)
        {
            text.Append(" abstain=").Append(abstain.GetProperty("reason").GetString())
                .Append(" nearest=[").Append(string.Join(',', abstain.GetProperty("nearest").EnumerateArray().Select(Analog))).Append(']');
        }

        text.Append(" analogs=[").Append(string.Join(',', root.GetProperty("analogs").EnumerateArray().Select(Analog))).Append(']');
        return text.ToString();
    }

    private static string Analog(JsonElement analog)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{analog.GetProperty("key").GetString()}:{analog.GetProperty("similarity").GetDouble():R}:{analog.GetProperty("targetMinutes").GetInt32()}{Why(analog)}");

    private static string Why(JsonElement analog)
        => analog.TryGetProperty("whySimilar", out var why) && why.ValueKind == JsonValueKind.Object ? ":" + why.GetRawText() : string.Empty;

    private static string Raw(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) ? value.GetRawText() : "absent";
}
