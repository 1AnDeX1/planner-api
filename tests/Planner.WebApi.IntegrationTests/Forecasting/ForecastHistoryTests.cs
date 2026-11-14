using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.Forecasting;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The history cache and the quality of the primitive engine on the demo history. The history is the real result of the import of
/// DEMO from the demo tracker. They share the application of the forecast tests and run after them, one test at a time.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class ForecastHistoryTests(ForecastFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CachedHistoryProvider Provider => fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>();

    private IMemoryCache Cache => fixture.Factory.Services.GetRequiredService<IMemoryCache>();

    private async Task<int> BumpIndexVersionAsync(Guid projectId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = await db.Projects.SingleAsync(p => p.Id == projectId, Ct);
        project.BumpIndexVersion(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(Ct);
        return project.IndexVersion;
    }

    private Task<int> IndexVersionAsync(Guid projectId)
        => fixture.QueryAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.IndexVersion).SingleAsync(Ct));

    // ---- 16. the cached history -----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task History_OfDemo_IsTheEligibleIssuesInOrder_WithDistinctTokens()
    {
        var projectId = fixture.Demo.ProjectId;
        await BumpIndexVersionAsync(projectId); // a miss for sure

        var snapshot = await Provider.GetAsync(projectId, Ct);

        var expected = Truth.Eligible("DEMO").Select(truth => truth.Key).Order(StringComparer.Ordinal).ToArray();
        snapshot.Issues.Count.ShouldBe(expected.Length);
        snapshot.Issues.Select(i => i.Key).Order(StringComparer.Ordinal).ShouldBe(expected);
        snapshot.ProjectId.ShouldBe(projectId);
        snapshot.IndexVersion.ShouldBe(await IndexVersionAsync(projectId));
        snapshot.Issues.Select(i => i.CompletedAt).ShouldBe(snapshot.Issues.Select(i => i.CompletedAt).Order());
        snapshot.Issues.ShouldAllBe(i => i.Tokens.Count > 0);
        snapshot.Issues.ShouldAllBe(i => i.ActiveMinutes == Truth.Of("DEMO").ByKey(i.Key).ActiveMinutes);
        snapshot.Issues.ShouldAllBe(i => i.IssueType == null || string.Equals(i.IssueType, i.IssueType.ToLowerInvariant(), StringComparison.Ordinal));
        snapshot.Find(snapshot.Issues[3].Id).ShouldBe(snapshot.Issues[3]);
        snapshot.Find(Guid.NewGuid()).ShouldBeNull();
    }

    [DockerFact]
    public async Task History_IsLoadedOncePerVersion_AndTheOldVersionIsDropped()
    {
        var projectId = fixture.Demo.ProjectId;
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
        var projectId = fixture.Demo.ProjectId;
        await BumpIndexVersionAsync(projectId);
        var loads = Provider.LoadCount;

        var snapshots = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Provider.GetAsync(projectId, Ct)));

        Provider.LoadCount.ShouldBe(loads + 1);
        snapshots.Distinct().Count().ShouldBe(1);
    }

    [DockerFact]
    public async Task History_AnIssueDeletedInTheTracker_DisappearsAfterTheVersionChanges()
    {
        var projectId = fixture.Demo.ProjectId;
        var victim = await fixture.QueryAsync(db => db.Issues.AsNoTracking().Where(i => i.ProjectId == projectId && i.IsEligible).OrderBy(i => i.ExternalKey).Select(i => i.Id).FirstAsync(Ct));
        await BumpIndexVersionAsync(projectId);
        (await Provider.GetAsync(projectId, Ct)).Find(victim).ShouldNotBeNull();

        try
        {
            await using (var scope = fixture.Factory.Services.CreateAsyncScope())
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
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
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
        var services = fixture.Factory.Services;

        services.GetRequiredService<IHistoryProvider>().ShouldBeSameAs(services.GetRequiredService<CachedHistoryProvider>());
    }

    // ---- 18. quality on the demo data (walk-forward) ----------------------------------------------------------------------------

    [Trait("Category", "Quality")]
    [DockerFact]
    public async Task Quality_OnTheLast200IssuesOfDemo_IsAcceptable()
    {
        var snapshot = await Provider.GetAsync(fixture.Demo.ProjectId, Ct);
        var parameters = await fixture.QueryAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == fixture.Demo.ProjectId).Select(p => p.ForecastParameters).SingleAsync(Ct));
        var engine = new SimpleForecastEngine(SimpleEngineSettings.Default);
        var ordered = snapshot.Issues.OrderBy(i => i.CompletedAt).ThenBy(i => i.Key, StringComparer.Ordinal).ToArray();
        var targets = ordered.Skip(ordered.Length - 200).ToArray();

        var evaluated = 0;
        var abstained = 0;
        var covered = 0;
        double engineError = 0;
        double medianError = 0;
        foreach (var target in targets)
        {
            // The forecast is made at the moment the target was completed: the pool is what was completed before it. The features are the
            // snapshot of the target (type, labels, components, complexity, tokens), as for a new issue.
            var request = new ForecastRequest(
                target.IssueType,
                target.Components,
                target.Labels,
                target.Complexity,
                target.Tokens,
                null,
                target.CompletedAt,
                new HashSet<Guid>(),
                new Dictionary<Guid, WeightHint>(),
                new HashSet<Guid>());

            var result = engine.Run(request, snapshot, parameters);
            if (result.Status != ForecastStatus.Ok)
            {
                abstained++;
                continue;
            }

            evaluated++;
            var actual = target.ActiveMinutes;
            if (result.P15Minutes <= actual && actual <= result.P85Minutes)
            {
                covered++;
            }

            engineError += Math.Abs(Math.Log(Math.Max(result.P50Minutes!.Value, 1)) - Math.Log(actual));

            var before = snapshot.Issues.Where(i => i.CompletedAt < target.CompletedAt).Select(i => i.ActiveMinutes).Order().ToArray();
            medianError += Math.Abs(Math.Log(before[before.Length / 2]) - Math.Log(actual));
        }

        evaluated.ShouldBeGreaterThan(0);
        var abstainRate = (double)abstained / targets.Length;
        var coverage = (double)covered / evaluated;
        var male = engineError / evaluated;
        var maleOfMedian = medianError / evaluated;

        var summary = string.Create(
            CultureInfo.InvariantCulture,
            $"walk-forward on the last {targets.Length} eligible issues of DEMO: evaluated={evaluated} abstained={abstained} ({abstainRate:P1}) coverage[P15,P85]={coverage:F3} MALE_engine={male:F3} MALE_projectMedian={maleOfMedian:F3}");
        Console.WriteLine(summary);
        TestContext.Current.SendDiagnosticMessage(summary);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "planner-quality-test-18.txt"), summary, Ct);

        abstainRate.ShouldBeLessThanOrEqualTo(0.10, summary);
        coverage.ShouldBeInRange(0.50, 0.90, summary);
        male.ShouldBeLessThanOrEqualTo(maleOfMedian, summary);
    }
}
