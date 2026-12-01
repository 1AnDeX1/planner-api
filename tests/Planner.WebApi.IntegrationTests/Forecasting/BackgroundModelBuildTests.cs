using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Forecasting;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// Plan 14, the background build of the cluster model (<see cref="BuildForecastModelJob"/>): it is asked for after a successful run and after a
/// change of the parameters, it leaves the model in the cache so that the next forecast does not build it again, a change of a parameter builds
/// it again, a forecast that comes before the job builds it itself, and a request and the job share one build. Since plan 20 the job builds
/// two models, one per variant of the features.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class BackgroundModelBuildTests
{
    private readonly ForecastFixture _fixture;

    public BackgroundModelBuildTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CachedForecastModelProvider Models => _fixture.Factory.Services.GetRequiredService<CachedForecastModelProvider>();

    private CachedHistoryProvider Histories => _fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>();

    private IMemoryCache Cache => _fixture.Factory.Services.GetRequiredService<IMemoryCache>();

    private async Task<SyncWorld> ImportedSmallAsync()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await world.StartSyncAcceptedAsync("full");
        return world;
    }

    private async Task RunJobAsync(Guid projectId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BuildForecastModelJob>().RunAsync(projectId, Ct);
    }

    private async Task<bool> IsCachedAsync(Guid projectId, ForecastParameters parameters)
    {
        var history = await Histories.GetAsync(projectId, Ct);
        return Cache.TryGetValue(CachedForecastModelProvider.CacheKey(projectId, history.IndexVersion, parameters, TextMode.Words), out _);
    }

    [DockerFact]
    public async Task ASuccessfulRun_AsksForTheModel_AfterItsCommit()
    {
        var before = _fixture.Factory.Warmer.Requested.Count;

        var world = await ImportedSmallAsync();

        _fixture.Factory.Warmer.Requested.Skip(before).ShouldContain(world.ProjectId);
    }

    [DockerFact]
    public async Task AFailedRun_DoesNotAskForTheModel()
    {
        // The second request for issues of the flaky tracker fails: the run fails half way.
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "DEMO", "https://flaky.fake.local");
        var before = _fixture.Factory.Warmer.Requested.Count;

        await world.StartSyncAcceptedAsync("full");

        _fixture.Factory.Warmer.Requested.Skip(before).ShouldNotContain(world.ProjectId);
    }

    [DockerFact]
    public async Task TheJob_LeavesTheModelInTheCache_AndTheNextForecastDoesNotBuildItAgain()
    {
        var world = await ImportedSmallAsync();
        var built = Models.BuildCount;

        await RunJobAsync(world.ProjectId);

        Models.BuildCount.ShouldBe(built + 2, "one model per variant of the features");
        (await IsCachedAsync(world.ProjectId, ForecastParameters.Default)).ShouldBeTrue();

        (await AdminSupport.CreateForecastAsync(world)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await AdminSupport.CreateForecastAsync(world)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await world.SendAsync(HttpMethod.Post, "/forecasts", new { title = "Export report", issueType = "story", confidentInTask = true })).StatusCode.ShouldBe(HttpStatusCode.Created);

        Models.BuildCount.ShouldBe(built + 2, "the forecasts of both variants used the models the job built");
    }

    [DockerFact]
    public async Task TheJob_IsIdempotent_ASecondRunIsACacheHit()
    {
        var world = await ImportedSmallAsync();
        await RunJobAsync(world.ProjectId);
        var built = Models.BuildCount;

        await RunJobAsync(world.ProjectId);

        Models.BuildCount.ShouldBe(built);
    }

    [DockerFact]
    public async Task AChangeOfAParameter_AsksForTheModel_AndTheJobBuildsTheNewOne()
    {
        var world = await ImportedSmallAsync();
        await RunJobAsync(world.ProjectId);
        var built = Models.BuildCount;
        var before = _fixture.Factory.Warmer.Requested.Count;

        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nCl = 12 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        _fixture.Factory.Warmer.Requested.Skip(before).ShouldBe([world.ProjectId]);
        await RunJobAsync(world.ProjectId);

        Models.BuildCount.ShouldBe(built + 2, "the models of the new parameters are built, one per variant");
        (await IsCachedAsync(world.ProjectId, ForecastParameters.Default with { NCl = 12 })).ShouldBeTrue();

        // The same value again changes nothing and asks for nothing.
        before = _fixture.Factory.Warmer.Requested.Count;
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nCl = 12 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        _fixture.Factory.Warmer.Requested.Count.ShouldBe(before);

        // Put back.
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nCl = 10 })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [DockerFact]
    public async Task ARejectedChange_AsksForNothing()
    {
        var world = await ImportedSmallAsync();
        var before = _fixture.Factory.Warmer.Requested.Count;

        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nCl = 1 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        _fixture.Factory.Warmer.Requested.Count.ShouldBe(before);
    }

    [DockerFact]
    public async Task WithoutTheJob_TheFirstForecastBuildsTheModelItself()
    {
        var world = await ImportedSmallAsync();
        var built = Models.BuildCount;
        (await IsCachedAsync(world.ProjectId, ForecastParameters.Default)).ShouldBeFalse("the job has not run");

        (await AdminSupport.CreateForecastAsync(world)).StatusCode.ShouldBe(HttpStatusCode.Created);

        Models.BuildCount.ShouldBe(built + 1);
        (await IsCachedAsync(world.ProjectId, ForecastParameters.Default)).ShouldBeTrue();
    }

    [DockerFact]
    public async Task ARequestAndTheJob_ShareOneBuild()
    {
        var world = await ImportedSmallAsync();
        var built = Models.BuildCount;

        var forecast = Task.Run(() => AdminSupport.CreateForecastAsync(world), Ct);
        var job = Task.Run(() => RunJobAsync(world.ProjectId), Ct);
        await Task.WhenAll(forecast, job);

        (await forecast).StatusCode.ShouldBe(HttpStatusCode.Created);
        Models.BuildCount.ShouldBe(built + 2, "whoever came second to the model at creation waited for the build of the first; the job built the final one too");
    }

    [DockerFact]
    public async Task TheJob_ForAProjectThatIsGone_EndsQuietly()
        => await Should.NotThrowAsync(() => RunJobAsync(Guid.NewGuid()));
}
