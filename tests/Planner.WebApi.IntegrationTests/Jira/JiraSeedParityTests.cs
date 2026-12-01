using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;

namespace Planner.WebApi.IntegrationTests.Jira;

/// <summary>Skipped unless <c>JIRA_PARITY_DIR</c> names a folder that holds <c>keys.json</c>.</summary>
public sealed class JiraParityFactAttribute : FactAttribute
{
    public const string Variable = "JIRA_PARITY_DIR";

    public JiraParityFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = "A manual check of plan 22: set JIRA_PARITY_DIR to a folder with keys.json (docs/jira-smoke.md).";
        }
    }
}

/// <summary>
/// Plan 22, step 2: the demo side of the comparison with a live Jira filled by <c>tools/Planner.JiraSeed</c>. It calls no Jira. The demo
/// tracker is cut down to the issues of the seed (<c>keys.json</c>: demo key → Jira key) and the same requests are forecast in three
/// variants: <c>demo</c> (as generated), <c>noResolution</c> (as a workflow that sets no resolution leaves them) and <c>jiraKeys</c> (also
/// under the keys of Jira, which decide the order the model is built in). It writes <c>requests.json</c> and <c>demo-results.json</c>.
/// </summary>
[Trait("Category", "ManualJiraSeed")]
public class JiraSeedParityTests
{
    private const int RequestsPerType = 4;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ForecastInput(string Title, string Description, string IssueType, IReadOnlyList<string> Components, IReadOnlyList<string> Labels);

    [JiraParityFact]
    public async Task TheSameIssuesOnTheDemoTracker_ForecastTheSameRequests()
    {
        var folder = Environment.GetEnvironmentVariable(JiraParityFactAttribute.Variable)!;
        var keys = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(Path.Combine(folder, "keys.json"), Ct))!;
        var demo = StandardFakeDataSource.Instance.Projects.Single(p => p.Key == "DEMO");

        // The requests: completed issues of the demo project that are not in Jira, a few of each type with different components.
        var requests = demo.Issues
            .Where(i => i.IsDone && !keys.ContainsKey(i.Key))
            .GroupBy(i => i.IssueType)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g => g.DistinctBy(i => i.Components[0]).Take(RequestsPerType))
            .Select(i => new ForecastInput(i.Summary, i.DescriptionPlain, i.IssueType, i.Components, i.Labels))
            .ToList();
        await File.WriteAllTextAsync(Path.Combine(folder, "requests.json"), JsonSerializer.Serialize(requests, Web), Ct);

        var results = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var variant in new[] { "demo", "noResolution", "jiraKeys" })
        {
            await using var factory = new ForecastApiFactory();
            Func<TrackerIssue, TrackerIssue> change = variant switch
            {
                "demo" => issue => issue,
                "noResolution" => issue => issue with { Resolution = null },
                _ => issue => issue with { Resolution = null, Key = keys[issue.Key] },
            };

            foreach (var issue in demo.Issues)
            {
                if (keys.ContainsKey(issue.Key))
                {
                    factory.Source.Replace("DEMO", issue.Key, change);
                }
                else
                {
                    factory.Source.Remove("DEMO", issue.Key);
                }
            }

            var world = await SyncWorld.SetUpAsync(factory, "DEMO");
            await world.StartSyncAcceptedAsync("full");
            world.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", world.Token);

            var quality = await world.Client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{world.ProjectId}/data-quality", Ct);
            var forecasts = new List<JsonElement>();
            foreach (var request in requests)
            {
                var response = await world.Client.PostAsJsonAsync($"/api/v1/projects/{world.ProjectId}/forecasts", request, Web, Ct);
                response.IsSuccessStatusCode.ShouldBeTrue(response.StatusCode.ToString());
                forecasts.Add(await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
            }

            results[variant] = new { quality, forecasts };
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "demo-results.json"), JsonSerializer.Serialize(results, Web), Ct);
    }
}
