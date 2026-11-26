namespace Planner.Infrastructure.Forecasting.Anthropic;

/// <summary>
/// Configuration section <c>Anthropic</c>: the service that extracts the concepts of a task for the text mode <c>claude</c>. The key comes only
/// from the environment (<c>Anthropic__ApiKey</c>) or user secrets, never from a settings file, and is never logged or returned. Without a
/// key the mode is not available.
/// </summary>
public sealed class AnthropicOptions
{
    public const string SectionName = "Anthropic";

    public string? ApiKey { get; set; }

    public string BaseUrl { get; set; } = "https://api.anthropic.com";

    /// <summary>
    /// The model that extracts the concepts: a dated name, so that the model does not change under the stored concepts and forecasts. It is part of
    /// the stored version of the concepts (<c>concepts-1/&lt;model&gt;</c>): another model extracts again. TODO(verify): the owner confirms the name against
    /// the vendor's documentation before the first real run.
    /// </summary>
    public string Model { get; set; } = "claude-haiku-4-5-20251001";

    /// <summary>The time one request may take, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 20;

    /// <summary>How many tasks one request carries (the background job).</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>How many requests the background job makes at once.</summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>How many times a request is repeated after a 429, a 5xx, a network error or a timeout (with an exponentially growing pause).</summary>
    public int MaxRetries { get; set; } = 3;
}
