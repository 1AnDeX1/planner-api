using Microsoft.Extensions.Options;

namespace Planner.Application.Features.Meta;

/// <summary>Configuration section <c>Forecasting</c>.</summary>
public sealed class ForecastingOptions
{
    public const string SectionName = "Forecasting";

    /// <summary>The name of the engine, the only one there is.</summary>
    public const string ClusterEngineName = "cluster";

    /// <summary>The forecast engine in use; any other value than <c>cluster</c> stops the application at start.</summary>
    public string Engine { get; set; } = ClusterEngineName;

    /// <summary>Section <c>Forecasting:HistoryCache</c>: also the lifetime of the cached model of clusters.</summary>
    public HistoryCacheOptions HistoryCache { get; set; } = new();
}

public sealed class HistoryCacheOptions
{
    /// <summary>How long an unused snapshot of a project's history, or a model built from it, stays in memory.</summary>
    public int SlidingMinutes { get; set; } = 30;
}

/// <summary>Checks the section when it is first used (and at start, where the host asks for that).</summary>
public sealed class ForecastingOptionsValidator : IValidateOptions<ForecastingOptions>
{
    public ValidateOptionsResult Validate(string? name, ForecastingOptions options)
    {
        var failures = new List<string>();

        if (!string.Equals(options.Engine, ForecastingOptions.ClusterEngineName, StringComparison.Ordinal))
        {
            failures.Add($"Forecasting:Engine '{options.Engine}': engine not available (the only engine is '{ForecastingOptions.ClusterEngineName}').");
        }

        if (options.HistoryCache.SlidingMinutes < 1)
        {
            failures.Add("Forecasting:HistoryCache:SlidingMinutes must be at least 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
