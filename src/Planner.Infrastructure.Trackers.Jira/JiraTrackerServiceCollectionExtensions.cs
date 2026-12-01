using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Infrastructure.Trackers.Jira.Http;
using Polly;
using Polly.Retry;

namespace Planner.Infrastructure.Trackers.Jira;

public static class JiraTrackerServiceCollectionExtensions
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    // A pause that Jira asks for is honoured, but a client does not wait longer than this inside a request of its own.
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Registers the Jira Cloud adapter. The composition root calls it without a condition; <c>/meta</c> reports Jira as available because an
    /// adapter is registered. Options come from the section <c>Trackers:Jira</c>; <paramref name="configure"/> overrides them (tests).
    /// </summary>
    public static IServiceCollection AddJiraTracker(this IServiceCollection services, Action<JiraOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Bound from the configuration when there is one (a plain container, as in tests, has none).
        var options = services.AddOptions<JiraOptions>()
            .Configure<IServiceProvider>((jira, provider) => provider.GetService<IConfiguration>()?.GetSection(JiraOptions.SectionName).Bind(jira));
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<JiraOptions>, JiraOptionsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJiraAuthProvider, BasicAuthProvider>();
        services.TryAddSingleton(provider => new ConcurrencyGate(provider.GetRequiredService<IOptions<JiraOptions>>().Value.MaxConcurrentRequests));
        services.TryAddTransient<ConcurrencyGateHandler>();
        services.TryAddSingleton<JiraSiteCache>();
        services.TryAddSingleton<JiraHttpClient>();
        services.TryAddSingleton<JiraIssueReader>();
        services.TryAddSingleton<JiraBacklogCache>();
        services.TryAddSingleton<JiraBacklogReader>();

        var client = services.AddHttpClient(JiraHttpClient.ClientName)
            // Our own, short log line instead of the one of the factory, which prints the whole address with its query.
            .RemoveAllLoggers()
            .RedactLoggedHeaders(["Authorization"])
            // The time of an attempt is limited by the resilience pipeline below, not by the client.
            .ConfigureHttpClient(http => http.Timeout = Timeout.InfiniteTimeSpan)
            // No cookies: the handler is shared by the connections of different owners, and every request signs in by itself.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseCookies = false });

        // Handlers run in the order they are added: the retry is the outer one, the gate of concurrent requests sits inside it (per attempt).
        client.AddResilienceHandler("jira", ConfigurePipeline);
        client.AddHttpMessageHandler<ConcurrencyGateHandler>();

        // The client of the requests that change something (plan 15). No resilience handler: a request that creates an issue is never
        // repeated. No redirects either, so that nothing is sent to an address other than the one of the connection, and no cookies.
        // No gate handler: JiraHttpClient takes the slot before it sends, so the time limit here does not count the waiting.
        services.AddHttpClient(JiraHttpClient.WriteClientName)
            .RemoveAllLoggers()
            .RedactLoggedHeaders(["Authorization"])
            .ConfigureHttpClient((provider, http) =>
                http.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<JiraOptions>>().Value.RequestTimeoutSeconds))
            // A connection of its own for every request: the handler of .NET may send a request again when a pooled connection turns out to be dead.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.Zero,
                UseCookies = false,
            });

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITrackerAdapter, JiraTrackerAdapter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITrackerIssueCreator, JiraIssueCreator>());
        return services;
    }

    private static void ConfigurePipeline(ResiliencePipelineBuilder<HttpResponseMessage> builder, ResilienceHandlerContext context)
    {
        var timeProvider = context.ServiceProvider.GetRequiredService<TimeProvider>();
        var timeout = TimeSpan.FromSeconds(context.ServiceProvider.GetRequiredService<IOptions<JiraOptions>>().Value.RequestTimeoutSeconds);

        builder.TimeProvider = timeProvider;

        // Up to four attempts: 429, 502, 503, 504 and network failures (a timeout of an attempt counts as one). All requests are reads, so they
        // may be repeated. The pause is the Retry-After of Jira, else 0.5 s, 1 s, 2 s with jitter, never more than 30 s.
        builder.AddRetry(new RetryStrategyOptions<HttpResponseMessage>
        {
            MaxRetryAttempts = MaxAttempts - 1,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = BaseDelay,
            MaxDelay = MaxDelay,
            ShouldHandle = args => ValueTask.FromResult(IsRetriable(args.Outcome)),
            DelayGenerator = args => ValueTask.FromResult(RetryAfter(args.Outcome.Result, timeProvider)),
        });

        builder.AddTimeout(timeout);
    }

    private static bool IsRetriable(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome.Exception is { } exception)
        {
            return exception is HttpRequestException or Polly.Timeout.TimeoutRejectedException or IOException;
        }

        return outcome.Result is { StatusCode: System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.BadGateway
            or System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.GatewayTimeout };
    }

    /// <summary>The pause named by <c>Retry-After</c> (seconds or a date), or <c>null</c> to use the backoff.</summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage? response, TimeProvider time)
    {
        var header = response?.Headers.RetryAfter;
        TimeSpan? delay = header?.Delta ?? (header?.Date is { } date ? date - time.GetUtcNow() : null);

        if (delay is null)
        {
            return null;
        }

        return delay.Value < TimeSpan.Zero ? TimeSpan.Zero : delay.Value > MaxRetryAfter ? MaxRetryAfter : delay.Value;
    }
}
