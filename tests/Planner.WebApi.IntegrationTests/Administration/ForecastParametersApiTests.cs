using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Planner.Infrastructure.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>Plan 09, test 10: changing the forecast parameters of a project with a real history, and what it does and does not affect.</summary>
[Collection(AdminTestGroup.Name)]
public class ForecastParametersApiTests(AdminFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] UnchangedOmegaKeys = ["type", "labels", "components", "complexity"];

    private static async Task<(Guid Id, int Analogs, string Status)> ReadForecastAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using var json = await response.ExpectAsync(status);
        return (
            json.RootElement.GetProperty("id").GetGuid(),
            json.RootElement.GetProperty("analogs").GetArrayLength(),
            json.RootElement.GetProperty("status").GetString()!);
    }

    private static async Task<int> ParameterChangesAsync(SyncWorld world)
    {
        using var json = await world.GetJsonAsync("/audit?action=parameters.changed&pageSize=100");
        return json.RootElement.GetProperty("totalCount").GetInt32();
    }

    [DockerFact]
    public async Task UpdateForecastParameters_ChangesTheNextForecast_ButNotTheOnesAlreadyMade()
    {
        var factory = fixture.Factory;
        var world = fixture.Parameters;
        var provider = factory.Services.GetRequiredService<CachedHistoryProvider>();
        var cache = factory.Services.GetRequiredService<IMemoryCache>();

        // A forecast with the defaults (k = 10): ten analogs.
        var first = await ReadForecastAsync(await AdminSupport.CreateForecastAsync(world), HttpStatusCode.Created);
        first.Status.ShouldBe("ok");
        first.Analogs.ShouldBe(10);

        // The other tests of this class change other keys of the same project: what must stay is what the project had just before.
        int nMinBefore;
        using (var stored = await world.GetJsonAsync(string.Empty))
        {
            nMinBefore = stored.RootElement.GetProperty("forecastParameters").GetProperty("nMin").GetInt32();
        }

        var versionsBefore = await AdminSupport.VersionsAsync(factory, world.ProjectId);
        cache.TryGetValue(CachedHistoryProvider.CacheKey(world.ProjectId, versionsBefore.Index), out _).ShouldBeTrue("the forecast loaded the history");

        using (var patched = await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { k = 5 })).ExpectAsync(HttpStatusCode.OK))
        {
            patched.RootElement.GetProperty("k").GetInt32().ShouldBe(5);
            patched.RootElement.GetProperty("nMin").GetInt32().ShouldBe(nMinBefore, "the other keys are as they were");
            patched.RootElement.GetProperty("activeInCurrentEngine").EnumerateArray().Select(key => key.GetString())
                .ShouldBe(["k", "nMin", "wMax", "omega", "riskMediumFrom", "riskHighFrom"]);
        }

        // The index version went up: the cached history is of the old version and a new one is loaded for the next forecast.
        var versionsAfter = await AdminSupport.VersionsAsync(factory, world.ProjectId);
        versionsAfter.Index.ShouldBe(versionsBefore.Index + 1);
        versionsAfter.Mapping.ShouldBe(versionsBefore.Mapping);
        versionsAfter.Complexity.ShouldBe(versionsBefore.Complexity);
        cache.TryGetValue(CachedHistoryProvider.CacheKey(world.ProjectId, versionsAfter.Index), out _).ShouldBeFalse("not loaded yet");

        var second = await ReadForecastAsync(await AdminSupport.CreateForecastAsync(world), HttpStatusCode.Created);
        second.Analogs.ShouldBe(5);
        cache.TryGetValue(CachedHistoryProvider.CacheKey(world.ProjectId, versionsAfter.Index), out _).ShouldBeTrue("loaded for the new version");
        provider.LoadCount.ShouldBeGreaterThan(0);

        // The first forecast keeps the parameters it was made with: recalculating it still gives ten analogs.
        var recalculated = await ReadForecastAsync(await world.SendAsync(HttpMethod.Post, $"/forecasts/{first.Id}/recalculate", new { }), HttpStatusCode.OK);
        recalculated.Analogs.ShouldBe(10);
        using (var reread = await world.GetJsonAsync($"/forecasts/{first.Id}"))
        {
            reread.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
            reread.RootElement.GetProperty("analogs").GetArrayLength().ShouldBe(10);
        }

        // The parameters of the project are what was set.
        using var project = await world.GetJsonAsync(string.Empty);
        project.RootElement.GetProperty("forecastParameters").GetProperty("k").GetInt32().ShouldBe(5);
    }

    [DockerFact]
    public async Task UpdateForecastParameters_NestedOmegaAndNullTauDays_AreMergedAsDocumented()
    {
        var factory = fixture.Factory;
        var world = fixture.Parameters;

        // Only omega.text changes; its neighbours stay.
        using (var patched = await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { omega = new { text = 0 } })).ExpectAsync(HttpStatusCode.OK))
        {
            var omega = patched.RootElement.GetProperty("omega");
            omega.GetProperty("text").GetDouble().ShouldBe(0);
            UnchangedOmegaKeys.ShouldAllBe(key => omega.GetProperty(key).GetDouble() == 1);
        }

        // tauDays: null is a value (no decay) and is stored as null; a key that is absent leaves it alone.
        using (var patched = await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { tauDays = (int?)null })).ExpectAsync(HttpStatusCode.OK))
        {
            patched.RootElement.GetProperty("tauDays").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { wMax = 25 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using (var project = await world.GetJsonAsync(string.Empty))
        {
            var parameters = project.RootElement.GetProperty("forecastParameters");
            parameters.GetProperty("tauDays").ValueKind.ShouldBe(JsonValueKind.Null, "still null after a patch that did not mention it");
            parameters.GetProperty("wMax").GetInt32().ShouldBe(25);
            parameters.GetProperty("omega").GetProperty("text").GetDouble().ShouldBe(0);
        }

        // And back to a finite value.
        using (var patched = await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { tauDays = 400 })).ExpectAsync(HttpStatusCode.OK))
        {
            patched.RootElement.GetProperty("tauDays").GetInt32().ShouldBe(400);
        }

        // The stored value is null in the database too (the JSON column), not the string "null" or a missing key.
        await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { tauDays = (int?)null });
        var stored = await factory.QueryAsync(db => db.Database
            .SqlQuery<string>($"SELECT (forecast_parameters->'tauDays')::text AS \"Value\" FROM planner.project WHERE id = {world.ProjectId}")
            .SingleAsync(Ct));
        stored.ShouldBe("null");
    }

    [DockerFact]
    public async Task UpdateForecastParameters_InvalidBodies_AreRefusedTogether_AndChangeNothing()
    {
        var world = fixture.Parameters;
        var before = await AdminSupport.VersionsAsync(fixture.Factory, world.ProjectId);
        var changesBefore = await ParameterChangesAsync(world);

        await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { riskMediumFrom = 0.7, riskHighFrom = 0.6 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "riskMediumFrom", "must_be_less_than_high");
        await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { foo = 1 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "foo", "unknown");
        await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 501 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "nMin", "out_of_range");
        await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { calibrationMin = 100 }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "calibrationMin", "must_not_exceed_window");
        await (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { omega = new { text = -1 } }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "omega.text", "out_of_range");

        // A value of the wrong type is a body the serializer would refuse for a typed model; here it is `invalid` on its key.
        var wrongType = new StringContent("""{"k":"five"}""", System.Text.Encoding.UTF8, "application/json");
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/projects/{world.ProjectId}/forecast-parameters") { Content = wrongType };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", world.Token);
        await (await world.Client.SendAsync(request, Ct)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "k", "invalid");

        // Every problem of one body comes back at once.
        var together = new StringContent("""{"foo":1,"k":"x","nMin":501,"riskMediumFrom":0.7,"riskHighFrom":0.6}""", System.Text.Encoding.UTF8, "application/json");
        var all = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/projects/{world.ProjectId}/forecast-parameters") { Content = together };
        all.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", world.Token);
        var response = await world.Client.SendAsync(all, Ct);
        using (var problem = await response.ExpectAsync(HttpStatusCode.BadRequest))
        {
            problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal)
                .ShouldBe(["foo", "k", "nMin", "riskMediumFrom"]);
        }

        (await AdminSupport.VersionsAsync(fixture.Factory, world.ProjectId)).ShouldBe(before);
        (await ParameterChangesAsync(world)).ShouldBe(changesBefore);
    }

    [DockerFact]
    public async Task UpdateForecastParameters_NothingChanged_LeavesNoTraceInTheVersionsOrTheJournal()
    {
        var factory = fixture.Factory;
        var world = fixture.Parameters;
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 30 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var versions = await AdminSupport.VersionsAsync(factory, world.ProjectId);
        var changes = await ParameterChangesAsync(world);

        // An empty object, the value it already has, no body at all.
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 30 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SyncWorld.SendAsync(world.Client, HttpMethod.Patch, $"/api/v1/projects/{world.ProjectId}/forecast-parameters", world.Token)).StatusCode
            .ShouldBe(HttpStatusCode.OK);

        (await AdminSupport.VersionsAsync(factory, world.ProjectId)).ShouldBe(versions);
        (await ParameterChangesAsync(world)).ShouldBe(changes);
    }
}
