using Microsoft.Extensions.Options;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Application.Features.Meta;

/// <summary>Configuration section <c>Forecasting</c>.</summary>
public sealed class ForecastingOptions
{
    public const string SectionName = "Forecasting";

    /// <summary>The name of the primitive engine, the only one that exists at this stage.</summary>
    public const string SimpleEngineName = "simple";

    /// <summary>The forecast engine in use; any other value than <c>simple</c> stops the application at start.</summary>
    public string Engine { get; set; } = SimpleEngineName;

    /// <summary>Section <c>Forecasting:Simple</c>: the thresholds of the primitive engine.</summary>
    public SimpleEngineOptions Simple { get; set; } = new();

    /// <summary>Section <c>Forecasting:HistoryCache</c>.</summary>
    public HistoryCacheOptions HistoryCache { get; set; } = new();
}

/// <summary>The thresholds of <see cref="SimpleForecastEngine"/>; the defaults are those of <see cref="SimpleEngineSettings.Default"/>.</summary>
public sealed class SimpleEngineOptions
{
    public double MinWeight { get; set; } = SimpleEngineSettings.Default.MinWeight;

    public double HighNEff { get; set; } = SimpleEngineSettings.Default.HighNEff;

    public double HighMeanSimilarity { get; set; } = SimpleEngineSettings.Default.HighMeanSimilarity;

    public double MediumNEff { get; set; } = SimpleEngineSettings.Default.MediumNEff;

    public double MediumMeanSimilarity { get; set; } = SimpleEngineSettings.Default.MediumMeanSimilarity;

    public SimpleEngineSettings ToSettings()
        => new(MinWeight, HighNEff, HighMeanSimilarity, MediumNEff, MediumMeanSimilarity);
}

public sealed class HistoryCacheOptions
{
    /// <summary>How long an unused snapshot of a project's history stays in memory.</summary>
    public int SlidingMinutes { get; set; } = 30;
}

/// <summary>Checks the section when it is first used (and at start, where the host asks for that).</summary>
public sealed class ForecastingOptionsValidator : IValidateOptions<ForecastingOptions>
{
    public ValidateOptionsResult Validate(string? name, ForecastingOptions options)
    {
        var failures = new List<string>();

        if (!string.Equals(options.Engine, ForecastingOptions.SimpleEngineName, StringComparison.Ordinal))
        {
            failures.Add($"Forecasting:Engine '{options.Engine}': engine not available (the only engine is '{ForecastingOptions.SimpleEngineName}').");
        }

        failures.AddRange(options.Simple.ToSettings().Validate().Select(v => $"Forecasting:Simple:{v.Field}: {v.Code}."));

        if (options.HistoryCache.SlidingMinutes < 1)
        {
            failures.Add("Forecasting:HistoryCache:SlidingMinutes must be at least 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Creates the engine the configuration names.</summary>
public static class ForecastEngineFactory
{
    public static IForecastEngine Create(ForecastingOptions options)
        => string.Equals(options.Engine, ForecastingOptions.SimpleEngineName, StringComparison.Ordinal)
            ? new SimpleForecastEngine(options.Simple.ToSettings())
            : throw new InvalidOperationException($"Forecasting:Engine '{options.Engine}': engine not available.");
}
