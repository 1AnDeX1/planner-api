using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Jobs;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Queues sync runs in Hangfire. The job client is taken when a job is queued, not when the scheduler is created, so that a process that
/// never queues anything (a test, the seeder) never opens Hangfire's storage.
/// </summary>
public sealed class HangfireJobScheduler : IJobScheduler
{
    private readonly IServiceProvider _services;

    public HangfireJobScheduler(IServiceProvider services)
    {
        _services = services;
    }

    public string EnqueueSync(Guid syncRunId)
        => _services.GetRequiredService<IBackgroundJobClient>().Enqueue<SyncJob>(job => job.RunAsync(syncRunId, CancellationToken.None));
}
