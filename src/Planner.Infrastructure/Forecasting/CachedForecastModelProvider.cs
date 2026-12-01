using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Features.Meta;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Forecasting;

/// <summary>
/// The model of clusters of a project, cached in memory by <c>(project, index version, variant of the features, the parameters the model
/// depends on, text mode)</c> (docs/forecasting.md). The variant (plan 20) comes from the history: the vocabulary, the idf and the clusters of
/// the final features are a model of their own, never shared with those at creation. It is built lazily by the first forecast after a change of the index version; concurrent requests for the same
/// key wait for one build. A model built from the whole history is valid for every moment after its newest issue, so only forecasts of such
/// moments use the cache; a recalculation of an old forecast (a moment before the newest issue) builds its own model and keeps none.
/// Loading a newer version of a project drops its older models; an unused model expires after <c>Forecasting:HistoryCache:SlidingMinutes</c>.
/// A failed build is not cached. A shared build does not belong to any request, so no request cancels it; the stopping of the application does
/// (the work would be thrown away, and the shutdown waits for the job that asked for it).
/// </summary>
public sealed partial class CachedForecastModelProvider : IForecastModelProvider
{
    private readonly IMemoryCache _cache;
    private readonly IOptions<ForecastingOptions> _options;
    private readonly ILogger<CachedForecastModelProvider> _logger;

    private readonly ConcurrentDictionary<ModelKey, Lazy<Task<ClusterModel>>> _building = new();
    private readonly Dictionary<Guid, ProjectEntries> _projects = [];
    private readonly object _gate = new();
    private int _builds;

    private readonly IHostApplicationLifetime _lifetime;

    public CachedForecastModelProvider(
        IMemoryCache cache,
        IOptions<ForecastingOptions> options,
        IHostApplicationLifetime lifetime,
        ILogger<CachedForecastModelProvider> logger)
    {
        _lifetime = lifetime;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    /// <summary>How many models were built, cached ones and not (for diagnostics and tests).</summary>
    public int BuildCount => Volatile.Read(ref _builds);

    /// <summary>The key of a model in the cache.</summary>
    public static object CacheKey(Guid projectId, int indexVersion, ForecastParameters parameters, TextMode mode)
        => CacheKey(projectId, indexVersion, FeatureVariant.Creation, parameters, mode);

    /// <summary>The key of a model of one variant of the features in the cache.</summary>
    public static object CacheKey(Guid projectId, int indexVersion, FeatureVariant variant, ForecastParameters parameters, TextMode mode)
        => ModelKey.Of(projectId, indexVersion, variant, parameters, mode);

    public async Task<ClusterModel> GetAsync(HistorySnapshot history, ForecastParameters parameters, TextMode mode, DateTimeOffset asOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(parameters);

        var newest = history.NewestCompletedAt;
        if (newest is { } latest && asOf <= latest)
        {
            // An old moment: the model would miss the issues completed since, so it is not the one the cache holds. It is this request's own.
            using var own = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.ApplicationStopping);
            var token = own.Token;
            return await Task.Run(() => Build(history, parameters, mode, asOf, cached: false, token), token);
        }

        var key = ModelKey.Of(history.ProjectId, history.IndexVersion, history.Variant, parameters, mode);
        if (_cache.TryGetValue(key, out ClusterModel? cached) && cached is not null)
        {
            return cached;
        }

        // The model holds the whole history, so its moment is the first one after the newest issue; any forecast of a later moment may use it.
        var modelAsOf = newest is { } n ? n.AddTicks(1) : DateTimeOffset.UnixEpoch;

        // The build is shared, so it does not belong to the request that happens to start it: it ignores that request's cancellation.
        var load = _building.GetOrAdd(key, k => new Lazy<Task<ClusterModel>>(() => BuildAndStoreAsync(k, history, parameters, mode, modelAsOf)));
        return await load.Value.WaitAsync(ct);
    }

    private async Task<ClusterModel> BuildAndStoreAsync(ModelKey key, HistorySnapshot history, ForecastParameters parameters, TextMode mode, DateTimeOffset modelAsOf)
    {
        try
        {
            var stopping = _lifetime.ApplicationStopping;
            var model = await Task.Run(() => Build(history, parameters, mode, modelAsOf, cached: true, stopping), stopping);
            Store(key, model);
            return model;
        }
        finally
        {
            // After a success the cache serves the key; after a failure the next request tries again.
            _building.TryRemove(key, out _);
        }
    }

    private ClusterModel Build(
        HistorySnapshot history, ForecastParameters parameters, TextMode mode, DateTimeOffset asOf, bool cached, CancellationToken ct)
    {
        Interlocked.Increment(ref _builds);

        var watch = Stopwatch.StartNew();
        var model = ClusterModelBuilder.Build(history, parameters, asOf, mode, profile: null, ct);
        watch.Stop();

        // Only counts and names of types: never the content of an issue.
        var perType = string.Join(", ", model.Types.Select(pair => $"{pair.Key}={pair.Value.K}"));
        var elapsed = watch.ElapsedMilliseconds;
        LogBuilt(_logger, history.ProjectId, history.IndexVersion, history.Variant, model.TextModeUsed, cached, model.UsableCount, perType, elapsed);

        return model;
    }

    private void Store(ModelKey key, ClusterModel model)
    {
        lock (_gate)
        {
            var known = _projects.TryGetValue(key.ProjectId, out var entries);

            // A build that finishes after a newer version was stored serves its caller but must not push that version out.
            if (known && key.IndexVersion < entries!.IndexVersion)
            {
                return;
            }

            if (!known || key.IndexVersion > entries!.IndexVersion)
            {
                if (known)
                {
                    // Cancelling the token evicts every model of the older version.
                    entries!.Expired.Cancel();
                    entries.Expired.Dispose();
                }

                entries = new ProjectEntries(key.IndexVersion, new CancellationTokenSource());
                _projects[key.ProjectId] = entries;
            }

            _cache.Set(
                key,
                model,
                new MemoryCacheEntryOptions
                {
                    SlidingExpiration = TimeSpan.FromMinutes(_options.Value.HistoryCache.SlidingMinutes),
                    ExpirationTokens = { new CancellationChangeToken(entries.Expired.Token) },
                });
        }
    }

    [LoggerMessage(
        EventId = 330,
        Level = LogLevel.Information,
        Message = "Cluster model of project {ProjectId} (index version {IndexVersion}, variant {FeatureVariant}, text {TextMode}, cached {Cached}): {IssueCount} issues, clusters per type [{ClustersPerType}], built in {ElapsedMs} ms")]
    private static partial void LogBuilt(
        ILogger logger,
        Guid projectId,
        int indexVersion,
        FeatureVariant featureVariant,
        TextMode textMode,
        bool cached,
        int issueCount,
        string clustersPerType,
        long elapsedMs);

    private sealed record ProjectEntries(int IndexVersion, CancellationTokenSource Expired);

    /// <summary>What a model depends on: the project's history (its version and variant) and the parameters the builder reads.</summary>
    private readonly record struct ModelKey(
        Guid ProjectId,
        int IndexVersion,
        FeatureVariant Variant,
        double AlphaText,
        double AlphaLabels,
        double AlphaArea,
        int NCl,
        long Seed,
        TextMode Mode)
    {
        public static ModelKey Of(Guid projectId, int indexVersion, FeatureVariant variant, ForecastParameters p, TextMode mode)
            => new(projectId, indexVersion, variant, p.AlphaText, p.AlphaLabels, p.AlphaArea, p.NCl, p.Seed, mode);
    }
}
