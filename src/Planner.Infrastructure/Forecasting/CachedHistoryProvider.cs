using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Features.Meta;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.Forecasting;

/// <summary>
/// The usable history of a project (with the words of every issue, repeats kept, and its concepts), cached in memory by <c>(project, index_version)</c> (docs/DATABASE.md, section 6, query 1).
/// <para>
/// The version is read <b>before</b> the data: in the worst case a key then holds newer data than its version says (harmless: the
/// next version will be loaded again), never older. Concurrent requests for one key wait for a single load. Loading a newer version of
/// a project drops the entry of the older one; an entry that is not used for <c>Forecasting:HistoryCache:SlidingMinutes</c> expires.
/// A failed load is not cached.
/// </para>
/// </summary>
public sealed class CachedHistoryProvider : IHistoryProvider
{
    private readonly IMemoryCache _cache;
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<ForecastingOptions> _options;
    private readonly ITextConceptExtractor _concepts;

    public CachedHistoryProvider(
        IMemoryCache cache,
        IServiceScopeFactory scopes,
        IOptions<ForecastingOptions> options,
        ITextConceptExtractor concepts)
    {
        _cache = cache;
        _scopes = scopes;
        _options = options;
        _concepts = concepts;
    }

    private readonly ConcurrentDictionary<(Guid ProjectId, int IndexVersion), Lazy<Task<HistorySnapshot>>> _loading = new();
    private readonly ConcurrentDictionary<Guid, int> _newestVersion = new();
    private readonly object _gate = new();
    private int _loads;

    /// <summary>How many times the history was read from the database (for diagnostics and tests).</summary>
    public int LoadCount => Volatile.Read(ref _loads);

    /// <summary>The key of a snapshot in the cache.</summary>
    public static object CacheKey(Guid projectId, int indexVersion) => (projectId, indexVersion);

    public async Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct)
    {
        var version = await ReadIndexVersionAsync(projectId, ct);
        var key = (projectId, version);

        if (_cache.TryGetValue(CacheKey(projectId, version), out HistorySnapshot? cached) && cached is not null)
        {
            return cached;
        }

        // The load is shared, so it does not belong to the request that happens to start it: it ignores that request's cancellation.
        var load = _loading.GetOrAdd(key, k => new Lazy<Task<HistorySnapshot>>(() => LoadAsync(k.ProjectId, k.IndexVersion)));
        return await load.Value.WaitAsync(ct);
    }

    private async Task<HistorySnapshot> LoadAsync(Guid projectId, int indexVersion)
    {
        try
        {
            var snapshot = await ReadHistoryAsync(projectId, indexVersion);
            Store(snapshot);
            return snapshot;
        }
        finally
        {
            // After a success the cache serves the key; after a failure the next request tries again.
            _loading.TryRemove((projectId, indexVersion), out _);
        }
    }

    private void Store(HistorySnapshot snapshot)
    {
        lock (_gate)
        {
            var known = _newestVersion.TryGetValue(snapshot.ProjectId, out var newest);

            // A load that finishes after a newer version was stored serves its caller but must not push that version out.
            if (known && snapshot.IndexVersion < newest)
            {
                return;
            }

            _cache.Set(
                CacheKey(snapshot.ProjectId, snapshot.IndexVersion),
                snapshot,
                new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(_options.Value.HistoryCache.SlidingMinutes) });

            // The older version is of no use any more.
            if (known && newest != snapshot.IndexVersion)
            {
                _cache.Remove(CacheKey(snapshot.ProjectId, newest));
            }

            _newestVersion[snapshot.ProjectId] = snapshot.IndexVersion;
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

    private async Task<HistorySnapshot> ReadHistoryAsync(Guid projectId, int indexVersion)
    {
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
            .ToListAsync(CancellationToken.None);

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
}
