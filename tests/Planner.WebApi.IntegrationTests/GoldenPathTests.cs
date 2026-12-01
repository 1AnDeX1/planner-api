using System.Net;
using System.Text.Json;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.Feedback;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

/// <summary>The application as a demo starts: the seed on, the demo tracker's data and the job queue under the test's control, limits off.</summary>
public sealed class GoldenPathApiFactory : SyncApiFactory
{
    /// <summary>A value for tests only; the real demo password comes from the environment.</summary>
    public const string Password = "demo-password-for-tests-only";

    protected override IReadOnlyDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Seed:Demo"] = "true",
        ["Seed:Password"] = Password,
    };
}

/// <summary>
/// The whole product in one test, from nothing to a result, as a user meets it (plan 11, 11.8). It is documentation written as code:
/// every step says what it proves. The same path, as requests, is <c>docs/demo.http</c>.
/// </summary>
[Trait("UC", "UC-02")]
[Trait("UC", "UC-03")]
[Trait("UC", "UC-04")]
[Trait("UC", "UC-05")]
[Trait("UC", "UC-07")]
[Trait("UC", "UC-09")]
public class GoldenPathTests : IClassFixture<GoldenPathApiFactory>
{
    private const string LeadEmail = "lead@demo.local";
    private const string DeveloperEmail = "dev@demo.local";
    private const string PrivateTitle = "Export download csv archive dump";
    private const string PrivateDescription = "Golden path confidential description quokkaquokka";

    private static readonly string[] ForbiddenKeys =
        ["primaryPersonId", "personId", "externalAccountId", "accountId", "password", "token", "credentials", "hash"];

    private static readonly string[] ExportComponents = ["export"];
    private static readonly string[] ExportLabels = ["export", "files"];

    private readonly GoldenPathApiFactory _factory;

    public GoldenPathTests(GoldenPathApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Every JSON answer of the path, kept for the last step, which looks through all of them.
    private readonly List<(string Call, string Body)> _answers = [];

    private async Task<JsonDocument> CallAsync(string name, HttpMethod method, string url, string? token, HttpStatusCode expected, object? body = null)
    {
        var response = await SyncWorld.SendAsync(_factory.CreateClient(), method, url, token, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, $"{name}: {text}");
        if (text.Length > 0)
        {
            _answers.Add((name, text));
        }

        return JsonDocument.Parse(text.Length > 0 ? text : "{}");
    }

    private async Task<(string Token, Guid UserId)> LoginAsync(string email)
    {
        using var json = await CallAsync($"login {email}", HttpMethod.Post, "/api/v1/auth/login", null, HttpStatusCode.OK, new { email, password = GoldenPathApiFactory.Password });
        return (json.RootElement.GetProperty("accessToken").GetString()!, json.RootElement.GetProperty("user").GetProperty("id").GetGuid());
    }

    private static JsonElement ProjectOf(JsonDocument projects, string key)
        => projects.RootElement.GetProperty("items").EnumerateArray().Single(project => project.GetProperty("externalKey").GetString() == key);

    private static IEnumerable<string> KeysIn(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var inner in KeysIn(property.Value))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var inner in KeysIn(item))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }

    [DockerFact]
    public async Task FromNothingToAForecastItsActualTimeAndAProfile_TheWholePathWorks()
    {
        var mark = _factory.Logs.Mark();

        // 1. GET /meta needs no sign-in and says what this deployment is: the cluster engine, the demo tracker on, registration open.
        using (var meta = await CallAsync("getMeta", HttpMethod.Get, "/api/v1/meta", null, HttpStatusCode.OK))
        {
            meta.RootElement.GetProperty("engine").GetString().ShouldBe("cluster");
            meta.RootElement.GetProperty("registrationEnabled").GetBoolean().ShouldBeTrue();
            meta.RootElement.GetProperty("trackers").EnumerateArray()
                .Single(tracker => tracker.GetProperty("type").GetString() == "fake").GetProperty("available").GetBoolean().ShouldBeTrue();
        }

        // 2. The team lead of the demo signs in with the password of the seed.
        var (lead, leadId) = await LoginAsync(LeadEmail);

        // 3. Their projects: DEMO has enough usable history to forecast (green), SMALL does not (red).
        Guid demoId;
        Guid smallId;
        using (var projects = await CallAsync("listProjects", HttpMethod.Get, "/api/v1/projects", lead, HttpStatusCode.OK))
        {
            var demo = ProjectOf(projects, "DEMO");
            var small = ProjectOf(projects, "SMALL");
            demoId = demo.GetProperty("id").GetGuid();
            smallId = small.GetProperty("id").GetGuid();
            demo.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("green");
            small.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");
        }

        var demoUrl = $"/api/v1/projects/{demoId}";

        // 4. The data quality report agrees with what the generator built: the usable issues, and where their target time comes from.
        using (var quality = await CallAsync("getDataQuality", HttpMethod.Get, $"{demoUrl}/data-quality", lead, HttpStatusCode.OK))
        {
            quality.RootElement.GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("DEMO").Count);
            quality.RootElement.GetProperty("targetSources").EnumerateArray().Sum(item => item.GetProperty("completedCount").GetInt32()).ShouldBe(Truth.Completed("DEMO").Count);
        }

        // 5. A forecast for a new issue: an answer with a range, and analogs that are real issues of the history.
        Guid forecastId;
        Guid firstAnalog;
        using (var created = await CallAsync("createForecast", HttpMethod.Post, $"{demoUrl}/forecasts", lead, HttpStatusCode.Created, new
               {
                   title = PrivateTitle,
                   description = PrivateDescription,
                   issueType = "story",
                   components = ExportComponents,
                   labels = ExportLabels,
                   userEstimateMinutes = 300,
               }))
        {
            var root = created.RootElement;
            root.GetProperty("status").GetString().ShouldBe("ok");
            root.GetProperty("revision").GetInt32().ShouldBe(1);
            root.GetProperty("analogs").GetArrayLength().ShouldBe(10);
            forecastId = root.GetProperty("id").GetGuid();
            firstAnalog = root.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
        }

        // 6. The first analog is thrown out as an anomaly and the forecast recalculated: revision 2, and the previous numbers are kept for "was / became".
        using (var recalculated = await CallAsync(
                   "recalculateForecast",
                   HttpMethod.Post,
                   $"{demoUrl}/forecasts/{forecastId}/recalculate",
                   lead,
                   HttpStatusCode.OK,
                   new { excluded = new[] { new { issueId = firstAnalog, reason = "anomaly" } } }))
        {
            recalculated.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
            recalculated.RootElement.GetProperty("previous").ValueKind.ShouldBe(JsonValueKind.Object);
            recalculated.RootElement.GetProperty("analogs").EnumerateArray()
                .Single(analog => analog.GetProperty("issueId").GetGuid() == firstAnalog).GetProperty("excluded").GetBoolean().ShouldBeTrue();
        }

        // 7. The forecast is tied to an open issue of the tracker (DEMO-672 is in progress there). Planner has not imported an open issue,
        // so there is nothing to show yet: no linked issue, no actual time.
        var openKey = FeedbackWorld.OpenKeys().Single(key => key == "DEMO-672");
        using (var linked = await CallAsync("linkForecast", HttpMethod.Put, $"{demoUrl}/forecasts/{forecastId}/link", lead, HttpStatusCode.OK, new { issueKey = openKey }))
        {
            linked.RootElement.GetProperty("linkedExternalKey").GetString().ShouldBe(openKey);
            linked.RootElement.GetProperty("linkedIssue").ValueKind.ShouldBe(JsonValueKind.Null);
            linked.RootElement.GetProperty("actual").ValueKind.ShouldBe(JsonValueKind.Null);
            linked.RootElement.GetProperty("actualStatus").GetString().ShouldBe("pending");
        }

        // 8. The issue is completed in the tracker and the next incremental import picks it up: the forecast now has the real time next to it.
        using (var connections = await CallAsync("listConnections", HttpMethod.Get, "/api/v1/connections", lead, HttpStatusCode.OK))
        {
            var connectionId = connections.RootElement.EnumerateArray().Single().GetProperty("id").GetGuid();
            var world = SyncWorld.Attach(_factory.CreateClient(), new Registered(LeadEmail, GoldenPathApiFactory.Password, leadId, lead), connectionId, demoId, "DEMO");

            _factory.Source.WithTimeSpent("DEMO", openKey, 180, FeedbackWorld.CompletedAt);
            _factory.Source.Complete("DEMO", openKey, FeedbackWorld.CompletedAt);
            await world.StartSyncAcceptedAsync("incremental");
        }

        using (var resolved = await CallAsync("getForecast", HttpMethod.Get, $"{demoUrl}/forecasts/{forecastId}", lead, HttpStatusCode.OK))
        {
            resolved.RootElement.GetProperty("linkedIssue").GetProperty("key").GetString().ShouldBe(openKey);
            resolved.RootElement.GetProperty("actual").GetProperty("effortMinutes").GetInt32().ShouldBe(180);
            resolved.RootElement.GetProperty("actualStatus").GetString().ShouldBe("available");
        }

        // 9. The developer signs in and says which tracker account is theirs; their own profile of accuracy is theirs alone and, with one
        // finished issue, still too thin to show numbers.
        var (developer, _) = await LoginAsync(DeveloperEmail);
        using (var claimed = await CallAsync("putTrackerLink", HttpMethod.Put, $"/api/v1/me/tracker-links/{demoId}", developer, HttpStatusCode.OK, new { externalAccountId = "acc-1" }))
        {
            claimed.RootElement.GetProperty("linked").GetBoolean().ShouldBeTrue();
        }

        using (var accuracy = await CallAsync("getMyAccuracy", HttpMethod.Get, $"/api/v1/me/accuracy?projectId={demoId}", developer, HttpStatusCode.OK))
        {
            accuracy.RootElement.GetProperty("projectId").GetGuid().ShouldBe(demoId);
        }

        // 10. "Can I trust it" is open to every member and anonymous by construction: months with too few authors are hidden.
        using (var trust = await CallAsync("getTrust", HttpMethod.Get, $"{demoUrl}/trust", developer, HttpStatusCode.OK))
        {
            trust.RootElement.TryGetProperty("overall", out _).ShouldBeTrue();
        }

        // 11. The team lead asks for 5 analogs instead of 10: the next forecast has exactly 5.
        using (var patched = await CallAsync("updateForecastParameters", HttpMethod.Patch, $"{demoUrl}/forecast-parameters", lead, HttpStatusCode.OK, new { analogsShown = 5 }))
        {
            patched.RootElement.GetProperty("analogsShown").GetInt32().ShouldBe(5);
        }

        using (var five = await CallAsync("createForecast (analogsShown = 5)", HttpMethod.Post, $"{demoUrl}/forecasts", lead, HttpStatusCode.Created, new
               {
                   title = PrivateTitle,
                   issueType = "story",
                   components = ExportComponents,
                   labels = ExportLabels,
               }))
        {
            five.RootElement.GetProperty("analogs").GetArrayLength().ShouldBe(5);
        }

        // 12. The journal of the project shows what the team lead did, not what anybody forecast, and not who is linked to which account.
        using (var audit = await CallAsync("listAuditEntries", HttpMethod.Get, $"{demoUrl}/audit?pageSize=100", lead, HttpStatusCode.OK))
        {
            var actions = audit.RootElement.GetProperty("items").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()!).ToList();
            actions.ShouldContain("parameters.changed");
            actions.ShouldContain("sync.requested");
            actions.ShouldNotContain(action => action.StartsWith("prediction.", StringComparison.Ordinal)
                                               || action.StartsWith("analog.", StringComparison.Ordinal)
                                               || action.StartsWith("tracker_link.", StringComparison.Ordinal));
        }

        // 13. SMALL is deleted, with its key as the confirmation; it is gone and DEMO is not touched.
        (await CallAsync("deleteProject", HttpMethod.Delete, $"/api/v1/projects/{smallId}", lead, HttpStatusCode.NoContent, new { confirmKey = "SMALL" })).Dispose();
        (await CallAsync("getProject (deleted)", HttpMethod.Get, $"/api/v1/projects/{smallId}", lead, HttpStatusCode.NotFound)).Dispose();
        (await CallAsync("getProject (kept)", HttpMethod.Get, demoUrl, lead, HttpStatusCode.OK)).Dispose();

        // 14. Privacy, the last walk over everything that was said: no answer has a key that names a person's account, a hash, a secret, and
        // the log of the application has nothing the users wrote or the tracker's directory knows.
        foreach (var (call, body) in _answers)
        {
            using var document = JsonDocument.Parse(body);
            KeysIn(document.RootElement).Intersect(ForbiddenKeys, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty($"the answer of {call} has a key that must never be returned");
        }

        var secrets = new List<(string Label, string Secret)>
        {
            ("the title of a forecast", PrivateTitle),
            ("the description of a forecast", PrivateDescription),
            ("the password of the seed", GoldenPathApiFactory.Password),
            ("a tracker account id", "acc-1"),
        };
        secrets.AddRange(Roster.People.Where(person => !person.IsBot).Select(person => ("a name from the directory of the tracker", person.DisplayName)));
        _factory.Logs.EventsSince(mark).ShouldNotContainSecrets([.. secrets]);
    }
}
