namespace Planner.Application.Abstractions.Jobs;

/// <summary>Hands work to the background job server. Implemented in Infrastructure (Hangfire); tests replace it.</summary>
public interface IJobScheduler
{
    /// <summary>Queues the execution of the sync run and returns the id of the background job.</summary>
    string EnqueueSync(Guid syncRunId);
}
