using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>Links a project of the user's connection to Planner. The key and the name come from the tracker, not from the client.</summary>
public sealed record CreateProjectCommand(Guid? ConnectionId, string? ExternalProjectId) : ICommand<ProjectDto>;

public sealed class CreateProjectValidator : AbstractValidator<CreateProjectCommand>
{
    public const int MaxExternalProjectIdLength = 200;

    public CreateProjectValidator()
    {
        RuleFor(x => x.ConnectionId)
            .Must(id => id is { } value && value != Guid.Empty).WithErrorCode("required");

        RuleFor(x => x.ExternalProjectId)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxExternalProjectIdLength).WithErrorCode("too_long");
    }
}

public sealed class CreateProjectHandler : ICommandHandler<CreateProjectCommand, ProjectDto>
{
    public const string AlreadyExistsCode = "project.already_exists";

    private readonly ICurrentUser _currentUser;
    private readonly ITrackerConnectionRepository _connections;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly IConnectionInfoFactory _infos;
    private readonly IProjectRepository _projects;
    private readonly IAuditLog _audit;
    private readonly ProjectDtoFactory _dtos;
    private readonly TimeProvider _timeProvider;

    public CreateProjectHandler(
        ICurrentUser currentUser,
        ITrackerConnectionRepository connections,
        ITrackerAdapterFactory adapters,
        IConnectionInfoFactory infos,
        IProjectRepository projects,
        IAuditLog audit,
        ProjectDtoFactory dtos,
        TimeProvider timeProvider)
    {
        _currentUser = currentUser;
        _connections = connections;
        _adapters = adapters;
        _infos = infos;
        _projects = projects;
        _audit = audit;
        _dtos = dtos;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ProjectDto>> HandleAsync(CreateProjectCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(_currentUser, _connections, command.ConnectionId!.Value, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        var adapter = _adapters.Get(connection.Type);
        if (adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        var infoResult = _infos.Create(connection);
        if (infoResult.IsFailure)
        {
            return infoResult.Error!;
        }

        var info = infoResult.Value;

        var listed = await adapter.ListProjectsAsync(info, ct);
        if (listed.IsFailure)
        {
            return listed.Error!;
        }

        var external = listed.Value.FirstOrDefault(project => string.Equals(project.ExternalId, command.ExternalProjectId, StringComparison.Ordinal));
        if (external is null)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["externalProjectId"] = ["not_found"] });
        }

        if (await _projects.ExistsAsync(connection.Id, external.Key, ct))
        {
            return Error.Conflict(AlreadyExistsCode);
        }

        var now = _timeProvider.GetUtcNow();
        var project = Project.Create(connection.Id, external.ExternalId, external.Key, external.Name, _currentUser.RequireUserId(), now);

        _projects.Add(project);
        _audit.Record(new AuditRecord(
            AuditActions.ProjectCreated,
            project.Id,
            "project",
            project.Id.ToString(),
            new Dictionary<string, object?> { ["externalKey"] = project.ExternalKey }));

        return await _dtos.CreateAsync(project, connection.Type, connection.AllowIssueCreation, ct);
    }
}
