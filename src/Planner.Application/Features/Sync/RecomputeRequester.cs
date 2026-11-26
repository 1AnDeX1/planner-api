using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary>Asks for the history of a project to be recomputed (after a change of status roles, calendar or complexity mapping).</summary>
public interface IRecomputeRequester
{
    /// <summary>
    /// Queues a <c>recompute</c> run unless the project already has an active one: that run looks for stale issues when it ends
    /// and asks again if there are any. Fails quietly when another run wins the race for the single active slot.
    /// </summary>
    Task RequestAsync(Guid projectId, CancellationToken ct);
}

public sealed class RecomputeRequester : IRecomputeRequester
{
    private readonly ISyncRunRepository _runs;
    private readonly IUnitOfWork _unitOfWork;
    private readonly SyncRunDispatcher _dispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public RecomputeRequester(
        ISyncRunRepository runs,
        IUnitOfWork unitOfWork,
        SyncRunDispatcher dispatcher,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        _runs = runs;
        _unitOfWork = unitOfWork;
        _dispatcher = dispatcher;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public async Task RequestAsync(Guid projectId, CancellationToken ct)
    {
        if (await _runs.HasActiveAsync(projectId, ct))
        {
            return;
        }

        // A unique-index violation (another run queued meanwhile) comes back as a failed result, which is exactly "nothing to do".
        await _unitOfWork.ExecuteAsync(
            _ =>
            {
                var run = SyncRun.Queue(projectId, SyncKind.Recompute, _currentUser.UserId, _timeProvider.GetUtcNow());
                _runs.Add(run);
                _unitOfWork.OnCommitted(token => _dispatcher.DispatchAsync(run.Id, token));
                return Task.FromResult(Result.Success(Unit.Value));
            },
            ct);
    }
}
