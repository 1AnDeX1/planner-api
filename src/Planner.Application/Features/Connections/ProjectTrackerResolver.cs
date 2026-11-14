using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

/// <summary>The adapter and the credentials to talk to the tracker of a project, for the duration of one call.</summary>
public sealed record ProjectTracker(ITrackerAdapter Adapter, ConnectionInfo Connection, string ProjectKey);

/// <summary>
/// Finds the tracker behind a project: its connection, the adapter for it and the decrypted credentials. Callers have checked the
/// access to the project already. A connection or an adapter that is gone is "the tracker is unavailable", as in the sync.
/// </summary>
public sealed class ProjectTrackerResolver(
    IProjectQueries projects,
    ITrackerConnectionRepository connections,
    ITrackerAdapterFactory adapters,
    IConnectionInfoFactory infos)
{
    public async Task<Result<ProjectTracker>> ResolveAsync(Guid projectId, CancellationToken ct)
    {
        var project = await projects.GetDetailsAsync(projectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var connection = await connections.GetAsync(project.ConnectionId, ct);
        var adapter = connection is null ? null : adapters.Get(connection.Type);
        if (connection is null || adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        var info = infos.Create(connection);
        if (info.IsFailure)
        {
            return info.Error!;
        }

        return new ProjectTracker(adapter, info.Value, project.ExternalKey);
    }
}
