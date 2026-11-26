namespace Planner.Application.Abstractions.Forecasting;

/// <summary>
/// Asks for the concepts of a project's history to be extracted in the background (the job <c>ExtractConceptsJob</c>). The caller has already
/// committed whatever the job depends on (a finished import, the switch of the text mode). Never throws: a job that cannot be queued is
/// logged, and the next import or switch tries again.
/// </summary>
public interface IConceptIndexScheduler
{
    void Request(Guid projectId);
}
