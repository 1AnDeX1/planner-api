using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// Plan 14, stage B: the model of clusters is built lazily by the first forecast after a change of the index version, once, and kept; a change
/// of the version invalidates it; concurrent forecasts wait for one build; a recalculation of an old forecast builds a model of its own.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class ForecastModelCacheTests
{
    private readonly ForecastFixture _fixture;

    public ForecastModelCacheTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CachedForecastModelProvider Models => _fixture.Factory.Services.GetRequiredService<CachedForecastModelProvider>();

    private CachedHistoryProvider Histories => _fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>();

    private IMemoryCache Cache => _fixture.Factory.Services.GetRequiredService<IMemoryCache>();

    private async Task<(SyncWorld World, HistorySnapshot History)> ImportedSmallAsync()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await world.StartSyncAcceptedAsync("full");
        return (world, await Histories.GetAsync(world.ProjectId, Ct));
    }

    private async Task BumpIndexVersionAsync(Guid projectId)
        => await _fixture.ChangeProjectAsync(projectId, project => project.BumpIndexVersion(DateTimeOffset.UtcNow));

    private static readonly DateTimeOffset Future = DateTimeOffset.UtcNow.AddDays(1);

    [DockerFact]
    public async Task TheModel_IsBuiltOnceForAVersion_AndServedFromTheCacheAfterwards()
    {
        var (_, history) = await ImportedSmallAsync();
        var parameters = ForecastParameters.Default;
        var built = Models.BuildCount;

        var first = await Models.GetAsync(history, parameters, TextMode.Words, Future, Ct);
        var second = await Models.GetAsync(history, parameters, TextMode.Words, Future.AddMinutes(5), Ct);

        second.ShouldBeSameAs(first);
        Models.BuildCount.ShouldBe(built + 1);
        Cache.TryGetValue(CachedForecastModelProvider.CacheKey(history.ProjectId, history.IndexVersion, parameters, TextMode.Words), out _).ShouldBeTrue();
        first.UsableCount.ShouldBe(history.Issues.Count);
    }

    [DockerFact]
    public async Task AChangeOfTheIndexVersion_InvalidatesTheModel_AndTheNextForecastBuildsAgain()
    {
        var (world, history) = await ImportedSmallAsync();
        var parameters = ForecastParameters.Default;
        await Models.GetAsync(history, parameters, TextMode.Words, Future, Ct);
        var built = Models.BuildCount;

        await BumpIndexVersionAsync(world.ProjectId);
        var next = await Histories.GetAsync(world.ProjectId, Ct);
        next.IndexVersion.ShouldBe(history.IndexVersion + 1);
        await Models.GetAsync(next, parameters, TextMode.Words, Future, Ct);

        Models.BuildCount.ShouldBe(built + 1);
        Cache.TryGetValue(CachedForecastModelProvider.CacheKey(world.ProjectId, history.IndexVersion, parameters, TextMode.Words), out _).ShouldBeFalse("the model of the older version is gone");
        Cache.TryGetValue(CachedForecastModelProvider.CacheKey(world.ProjectId, next.IndexVersion, parameters, TextMode.Words), out _).ShouldBeTrue();
    }

    [DockerFact]
    public async Task ConcurrentForecasts_WaitForOneBuild()
    {
        var (_, history) = await ImportedSmallAsync();
        var built = Models.BuildCount;

        var models = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(
            () => Models.GetAsync(history, ForecastParameters.Default, TextMode.Words, Future, Ct), Ct)));

        Models.BuildCount.ShouldBe(built + 1);
        models.Distinct().Count().ShouldBe(1);
    }

    [DockerFact]
    public async Task TheKey_HoldsTheParametersTheModelDependsOn_AndTheMode()
    {
        var (_, history) = await ImportedSmallAsync();
        var built = Models.BuildCount;
        var defaults = ForecastParameters.Default;

        var a = await Models.GetAsync(history, defaults, TextMode.Words, Future, Ct);
        var otherWeights = await Models.GetAsync(history, defaults with { AlphaText = 1, AlphaLabels = 0, AlphaArea = 0 }, TextMode.Words, Future, Ct);
        var otherSeed = await Models.GetAsync(history, defaults with { Seed = 7 }, TextMode.Words, Future, Ct);
        var claude = await Models.GetAsync(history, defaults, TextMode.Claude, Future, Ct);

        new[] { a, otherWeights, otherSeed, claude }.Distinct().Count().ShouldBe(4);
        Models.BuildCount.ShouldBe(built + 4);
        claude.TextModeUsed.ShouldBe(TextMode.Words, "no concepts are extracted in this project");
        claude.FallbackReason.ShouldBe(TextFallbackReason.IndexIncomplete);

        // What the model does not depend on does not make a new one.
        var sameModel = await Models.GetAsync(history, defaults with { NMin = 9, SMin = 0.3, WMax = 20, AnalogsShown = 3, KMinGroup = 5 }, TextMode.Words, Future, Ct);
        sameModel.ShouldBeSameAs(a);
        Models.BuildCount.ShouldBe(built + 4);
    }

    [DockerFact]
    public async Task ARecalculationAtAnOldMoment_BuildsItsOwnModel_AndKeepsNone()
    {
        var (_, history) = await ImportedSmallAsync();
        var parameters = ForecastParameters.Default;
        var cached = await Models.GetAsync(history, parameters, TextMode.Words, Future, Ct);
        var built = Models.BuildCount;

        // A moment before the newest issue of the history: the cached model knows an issue that had not been completed then.
        var old = history.NewestCompletedAt!.Value.AddMinutes(-1);
        var first = await Models.GetAsync(history, parameters, TextMode.Words, old, Ct);
        var second = await Models.GetAsync(history, parameters, TextMode.Words, old, Ct);

        first.ShouldNotBeSameAs(cached);
        second.ShouldNotBeSameAs(first);
        Models.BuildCount.ShouldBe(built + 2, "an uncached model is built every time");
        first.UsableCount.ShouldBeLessThan(cached.UsableCount);
        first.NewestCompletedAt!.Value.ShouldBeLessThan(old);

        // The cached one is untouched and still served.
        (await Models.GetAsync(history, parameters, TextMode.Words, Future, Ct)).ShouldBeSameAs(cached);
    }

    [DockerFact]
    public async Task TheModelOfTheCache_IsValidForEveryMomentAfterTheNewestIssue()
    {
        var (_, history) = await ImportedSmallAsync();
        var model = await Models.GetAsync(history, ForecastParameters.Default, TextMode.Words, Future, Ct);

        // Its own moment is the first one after the newest issue, so that a forecast of any later moment may use it (the engine refuses an earlier one).
        model.AsOf.ShouldBe(history.NewestCompletedAt!.Value.AddTicks(1));
        model.NewestCompletedAt.ShouldBe(history.NewestCompletedAt);
    }

    [DockerFact]
    public async Task Forecasts_OverHttp_ShareTheModel_ButNotAcrossAChangeOfTheParameters()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await world.StartSyncAcceptedAsync("full");
        var theme = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible)
            .Select(i => new { i.Features!.IssueType, i.Features.Summary }).FirstAsync(Ct));

        async Task ForecastAsync()
        {
            var response = await SyncWorld.SendAsync(
                world.Client,
                HttpMethod.Post,
                $"/api/v1/projects/{world.ProjectId}/forecasts",
                world.Token,
                new { title = theme.Summary, issueType = theme.IssueType });
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        }

        await ForecastAsync();
        var built = Models.BuildCount;
        await ForecastAsync();
        await ForecastAsync();
        Models.BuildCount.ShouldBe(built, "the model is built by the first forecast of a version only");

        var patched = await SyncWorld.SendAsync(world.Client, HttpMethod.Patch, $"/api/v1/projects/{world.ProjectId}/forecast-parameters", world.Token, new { alphaText = 0.4, alphaLabels = 0.3, alphaArea = 0.3 });
        patched.StatusCode.ShouldBe(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(Ct));
        await ForecastAsync();
        Models.BuildCount.ShouldBe(built + 1, "new parameters, a new version, a new model");
    }
}
