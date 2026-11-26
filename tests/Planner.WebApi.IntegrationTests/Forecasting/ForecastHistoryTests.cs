using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Forecasting;
using Planner.Infrastructure.Forecasting;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The history cache on the demo history. The history is the real result of the import of DEMO from the demo tracker. The quality of the
/// forecast is in <see cref="ForecastQualityTests"/>.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class ForecastHistoryTests
{
    private readonly ForecastFixture _fixture;

    public ForecastHistoryTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CachedHistoryProvider Provider => _fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>();

    private IMemoryCache Cache => _fixture.Factory.Services.GetRequiredService<IMemoryCache>();

    private async Task<int> BumpIndexVersionAsync(Guid projectId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = await db.Projects.SingleAsync(p => p.Id == projectId, Ct);
        project.BumpIndexVersion(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(Ct);
        return project.IndexVersion;
    }

    private Task<int> IndexVersionAsync(Guid projectId)
        => _fixture.QueryAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.IndexVersion).SingleAsync(Ct));

    // ---- 16. the cached history -----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task History_OfDemo_IsTheEligibleIssuesInOrder_WithDistinctTokens()
    {
        var projectId = _fixture.Demo.ProjectId;
        await BumpIndexVersionAsync(projectId); // a miss for sure

        var snapshot = await Provider.GetAsync(projectId, Ct);

        var expected = Truth.Eligible("DEMO").Select(truth => truth.Key).Order(StringComparer.Ordinal).ToArray();
        snapshot.Issues.Count.ShouldBe(expected.Length);
        snapshot.Issues.Select(i => i.Key).Order(StringComparer.Ordinal).ShouldBe(expected);
        snapshot.ProjectId.ShouldBe(projectId);
        snapshot.IndexVersion.ShouldBe(await IndexVersionAsync(projectId));
        snapshot.Issues.Select(i => i.CompletedAt).ShouldBe(snapshot.Issues.Select(i => i.CompletedAt).Order());
        snapshot.Issues.ShouldAllBe(i => i.Tokens.Count > 0);
        snapshot.Issues.ShouldAllBe(i => i.TargetMinutes == Truth.Of("DEMO").ByKey(i.Key).TargetMinutes && i.TargetSource == Truth.Of("DEMO").ByKey(i.Key).TargetSource);
        snapshot.Issues.ShouldAllBe(i => i.IssueType == null || string.Equals(i.IssueType, i.IssueType.ToLowerInvariant(), StringComparison.Ordinal));
        snapshot.Find(snapshot.Issues[3].Id).ShouldBe(snapshot.Issues[3]);
        snapshot.Find(Guid.NewGuid()).ShouldBeNull();
    }

    [DockerFact]
    public async Task History_IsLoadedOncePerVersion_AndTheOldVersionIsDropped()
    {
        var projectId = _fixture.Demo.ProjectId;
        var oldVersion = await BumpIndexVersionAsync(projectId);
        await Provider.GetAsync(projectId, Ct);
        Cache.TryGetValue(CachedHistoryProvider.CacheKey(projectId, oldVersion), out _).ShouldBeTrue();

        var loads = Provider.LoadCount;
        var again = await Provider.GetAsync(projectId, Ct);
        (await Provider.GetAsync(projectId, Ct)).ShouldBeSameAs(again);
        Provider.LoadCount.ShouldBe(loads, "the second and third calls are served from the cache");

        var newVersion = await BumpIndexVersionAsync(projectId);
        newVersion.ShouldBe(oldVersion + 1);
        var fresh = await Provider.GetAsync(projectId, Ct);

        Provider.LoadCount.ShouldBe(loads + 1);
        fresh.IndexVersion.ShouldBe(newVersion);
        Cache.TryGetValue(CachedHistoryProvider.CacheKey(projectId, newVersion), out _).ShouldBeTrue();
        Cache.TryGetValue(CachedHistoryProvider.CacheKey(projectId, oldVersion), out _).ShouldBeFalse("the entry of the previous version is removed");
    }

    [DockerFact]
    public async Task History_TwentyParallelRequests_ShareOneLoad()
    {
        var projectId = _fixture.Demo.ProjectId;
        await BumpIndexVersionAsync(projectId);
        var loads = Provider.LoadCount;

        var snapshots = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Provider.GetAsync(projectId, Ct)));

        Provider.LoadCount.ShouldBe(loads + 1);
        snapshots.Distinct().Count().ShouldBe(1);
    }

    [DockerFact]
    public async Task History_AnIssueDeletedInTheTracker_DisappearsAfterTheVersionChanges()
    {
        var projectId = _fixture.Demo.ProjectId;
        var victim = await _fixture.QueryAsync(db => db.Issues.AsNoTracking().Where(i => i.ProjectId == projectId && i.IsEligible).OrderBy(i => i.ExternalKey).Select(i => i.Id).FirstAsync(Ct));
        await BumpIndexVersionAsync(projectId);
        (await Provider.GetAsync(projectId, Ct)).Find(victim).ShouldNotBeNull();

        try
        {
            await using (var scope = _fixture.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Issues.Where(i => i.Id == victim).ExecuteUpdateAsync(u => u.SetProperty(i => i.DeletedInTracker, true), Ct);
            }

            (await Provider.GetAsync(projectId, Ct)).Find(victim).ShouldNotBeNull("the cache still serves the version it holds");
            await BumpIndexVersionAsync(projectId);

            (await Provider.GetAsync(projectId, Ct)).Find(victim).ShouldBeNull();
        }
        finally
        {
            await using var scope = _fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Issues.Where(i => i.Id == victim).ExecuteUpdateAsync(u => u.SetProperty(i => i.DeletedInTracker, false), Ct);
            await BumpIndexVersionAsync(projectId);
        }
    }

    [DockerFact]
    public async Task History_OfAProjectThatDoesNotExist_Throws()
        => await Should.ThrowAsync<InvalidOperationException>(() => Provider.GetAsync(Guid.NewGuid(), Ct));

    [DockerFact]
    public void History_IsRegisteredOnceAsASingleton()
    {
        var services = _fixture.Factory.Services;

        services.GetRequiredService<IHistoryProvider>().ShouldBeSameAs(services.GetRequiredService<CachedHistoryProvider>());
    }
}
