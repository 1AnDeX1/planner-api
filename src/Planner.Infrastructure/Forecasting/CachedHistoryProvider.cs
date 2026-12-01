using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Meta;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.Forecasting;

/// <summary>
/// The usable history of a project (with the words of every issue, repeats kept, and its concepts), cached in memory by
/// <c>(project, index_version, variant)</c> (docs/DATABASE.md, section 6, query 1). The variant (plan 20) says whose features the issues carry:
/// those at creation (<c>issue_features</c>) or the final ones (<c>issue_features_final</c>); one index version serves both.
/// <para>
/// The version is read <b>before</b> the data: in the worst case a key then holds newer data than its version says (harmless: the
/// next version will be loaded again), never older. Concurrent requests for one key wait for a single load. Loading a newer version of
/// a project drops the entry of the older one; an entry that is not used for <c>Forecasting:HistoryCache:SlidingMinutes</c> expires.
/// A failed load is not cached. The stopping of the application cancels a load (no request does: the load is shared).
/// </para>
/// <para>
/// Before the history of the final variant is read, the usable issues without final features of the current version get them
/// (<see cref="FinalFeaturesBackfill"/>, from the stored fields, no tracker): the final history is never a part of the usable issues. That
/// writes no new data a forecast could see differently (the same fields give the same features), so the index version is not raised.
/// </para>
/// </summary>
public sealed class CachedHistoryProvider : IHistoryProvider
{
    private readonly IMemoryCache _cache;
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<ForecastingOptions> _options;
    private readonly ITextConceptExtractor _concepts;
    private readonly IHostApplicationLifetime _lifetime;

    public CachedHistoryProvider(
        IMemoryCache cache,
        IServiceScopeFactory scopes,
        IOptions<ForecastingOptions> options,
        ITextConceptExtractor concepts,
        IHostApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
        _cache = cache;
        _scopes = scopes;
        _options = options;
        _concepts = concepts;
    }

    private readonly ConcurrentDictionary<(Guid ProjectId, int IndexVersion, FeatureVariant Variant), Lazy<Task<HistorySnapshot>>> _loading = new();
    private readonly ConcurrentDictionary<(Guid ProjectId, FeatureVariant Variant), int> _newestVersion = new();
    private readonly object _gate = new();
    private int _loads;

    /// <summary>How many times the history was read from the database (for diagnostics and tests).</summary>
    public int LoadCount => Volatile.Read(ref _loads);

    private int _finalBuilt;

    /// <summary>How many issues got their final features while a history was loaded (for diagnostics and tests).</summary>
    public int FinalFeaturesBuilt => Volatile.Read(ref _finalBuilt);

    /// <summary>The key of a snapshot in the cache.</summary>
    public static object CacheKey(Guid projectId, int indexVersion) => CacheKey(projectId, indexVersion, FeatureVariant.Creation);

    /// <summary>The key of a snapshot of one variant in the cache.</summary>
    public static object CacheKey(Guid projectId, int indexVersion, FeatureVariant variant) => (projectId, indexVersion, variant);

    public Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct) => GetAsync(projectId, FeatureVariant.Creation, ct);

    public async Task<HistorySnapshot> GetAsync(Guid projectId, FeatureVariant variant, CancellationToken ct)
    {
        var version = await ReadIndexVersionAsync(projectId, ct);
        var key = (projectId, version, variant);

        if (_cache.TryGetValue(CacheKey(projectId, version, variant), out HistorySnapshot? cached) && cached is not null)
        {
            return cached;
        }

        // The load is shared, so it does not belong to the request that happens to start it: it ignores that request's cancellation.
        var load = _loading.GetOrAdd(key, k => new Lazy<Task<HistorySnapshot>>(() => LoadAsync(k.ProjectId, k.IndexVersion, k.Variant)));
        return await load.Value.WaitAsync(ct);
    }

    private async Task<HistorySnapshot> LoadAsync(Guid projectId, int indexVersion, FeatureVariant variant)
    {
        try
        {
            if (variant == FeatureVariant.Final)
            {
                await FillFinalFeaturesAsync(projectId);
            }

            var snapshot = await ReadHistoryAsync(projectId, indexVersion, variant);
            Store(snapshot);
            return snapshot;
        }
        finally
        {
            // After a success the cache serves the key; after a failure the next request tries again.
            _loading.TryRemove((projectId, indexVersion, variant), out _);
        }
    }

    private async Task FillFinalFeaturesAsync(Guid projectId)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var filled = await scope.ServiceProvider.GetRequiredService<FinalFeaturesBackfill>().FillAsync(projectId, _lifetime.ApplicationStopping);
        if (filled.IsFailure)
        {
            // A forecast of the final variant must not run on a part of the history: no history rather than a partial one.
            throw new InvalidOperationException("The final features of the project " + projectId + " could not be built (" + filled.Error!.Code + ").");
        }

        Interlocked.Add(ref _finalBuilt, filled.Value);
    }

    private void Store(HistorySnapshot snapshot)
    {
        lock (_gate)
        {
            var known = _newestVersion.TryGetValue((snapshot.ProjectId, snapshot.Variant), out var newest);

            // A load that finishes after a newer version was stored serves its caller but must not push that version out.
            if (known && snapshot.IndexVersion < newest)
            {
                return;
            }

            _cache.Set(
                CacheKey(snapshot.ProjectId, snapshot.IndexVersion, snapshot.Variant),
                snapshot,
                new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(_options.Value.HistoryCache.SlidingMinutes) });

            // The older version is of no use any more.
            if (known && newest != snapshot.IndexVersion)
            {
                _cache.Remove(CacheKey(snapshot.ProjectId, newest, snapshot.Variant));
            }

            _newestVersion[(snapshot.ProjectId, snapshot.Variant)] = snapshot.IndexVersion;
        }
    }

    private async Task<int> ReadIndexVersionAsync(Guid projectId, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var version = await db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => (int?)p.IndexVersion)
            .SingleOrDefaultAsync(ct);

        return version ?? throw new InvalidOperationException($"The project {projectId} does not exist.");
    }

    private async Task<HistorySnapshot> ReadHistoryAsync(Guid projectId, int indexVersion, FeatureVariant variant)
    {
        if (variant == FeatureVariant.Final)
        {
            return await ReadFinalHistoryAsync(projectId, indexVersion);
        }

        Interlocked.Increment(ref _loads);

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // The snapshot of the features, never the current fields of the issue (rule 9 of the project): nothing the issue became later
        // may leak into what it looks like to a forecast.
        var rows = await db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker)
            .OrderBy(i => i.CompletedAt)
            .ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id,
                i.ExternalKey,
                i.Features!.IssueType,
                i.Features!.Labels,
                i.Features!.Components,
                i.Features!.Tokens,
                i.Features!.Concepts,
                i.Features!.ConceptsVersion,
                i.CompletedAt,
                i.TargetMinutes,
                i.TargetSource,
                i.OriginalEstimateMinutes,
            })
            .ToListAsync(_lifetime.ApplicationStopping);

        var issues = new List<HistoricalIssue>(rows.Count);
        foreach (var row in rows)
        {
            issues.Add(new HistoricalIssue(
                row.Id,
                row.ExternalKey,
                FeatureNormalizer.NormalizeType(row.IssueType),
                new HashSet<string>(row.Labels, StringComparer.Ordinal),
                new HashSet<string>(row.Components, StringComparer.Ordinal),
                row.Tokens,

                // Concepts of another version (an older prompt) are as good as none: they are extracted again.
                string.Equals(row.ConceptsVersion, _concepts.Version, StringComparison.Ordinal) ? row.Concepts : null,
                row.CompletedAt!.Value,
                row.TargetMinutes!.Value,
                row.OriginalEstimateMinutes,
                row.TargetSource!.Value));
        }

        return new HistorySnapshot(projectId, indexVersion, issues);
    }

    // The final variant (plan 20): the same issues, with the features they have now. Only the issues whose final features are of the current
    // version take part; the backfill before the read makes that all of them.
    private async Task<HistorySnapshot> ReadFinalHistoryAsync(Guid projectId, int indexVersion)
    {
        Interlocked.Increment(ref _loads);

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker)
            .Where(i => i.FinalFeatures != null && i.FinalFeatures.FeatureVersion == IssueFeatures.CurrentVersion)
            .OrderBy(i => i.CompletedAt)
            .ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id,
                i.ExternalKey,
                i.FinalFeatures!.IssueType,
                i.FinalFeatures!.Labels,
                i.FinalFeatures!.Components,
                i.FinalFeatures!.Tokens,
                i.FinalFeatures!.Concepts,
                i.FinalFeatures!.ConceptsVersion,
                i.CompletedAt,
                i.TargetMinutes,
                i.TargetSource,
                i.OriginalEstimateMinutes,
            })
            .ToListAsync(_lifetime.ApplicationStopping);

        var issues = new List<HistoricalIssue>(rows.Count);
        foreach (var row in rows)
        {
            issues.Add(new HistoricalIssue(
                row.Id,
                row.ExternalKey,
                FeatureNormalizer.NormalizeType(row.IssueType),
                new HashSet<string>(row.Labels, StringComparer.Ordinal),
                new HashSet<string>(row.Components, StringComparer.Ordinal),
                row.Tokens,
                string.Equals(row.ConceptsVersion, _concepts.Version, StringComparison.Ordinal) ? row.Concepts : null,
                row.CompletedAt!.Value,
                row.TargetMinutes!.Value,
                row.OriginalEstimateMinutes,
                row.TargetSource!.Value));
        }

        return new HistorySnapshot(projectId, indexVersion, issues, FeatureVariant.Final);
    }
}
