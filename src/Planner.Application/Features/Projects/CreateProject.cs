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

public sealed class CreateProjectHandler(
    ICurrentUser currentUser,
    ITrackerConnectionRepository connections,
    ITrackerAdapterFactory adapters,
    IConnectionInfoFactory infos,
    IProjectRepository projects,
    IAuditLog audit,
    ProjectDtoFactory dtos,
    TimeProvider timeProvider) : ICommandHandler<CreateProjectCommand, ProjectDto>
{
    public const string AlreadyExistsCode = "project.already_exists";

    public async Task<Result<ProjectDto>> HandleAsync(CreateProjectCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(currentUser, connections, command.ConnectionId!.Value, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        var adapter = adapters.Get(connection.Type);
        if (adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        var infoResult = infos.Create(connection);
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

        if (await projects.ExistsAsync(connection.Id, external.Key, ct))
        {
            return Error.Conflict(AlreadyExistsCode);
        }

        var statuses = await adapter.ListStatusesAsync(info, external.Key, ct);
        if (statuses.IsFailure)
        {
            return statuses.Error!;
        }

        var now = timeProvider.GetUtcNow();
        var project = Project.Create(connection.Id, external.ExternalId, external.Key, external.Name, currentUser.RequireUserId(), now);
        foreach (var status in statuses.Value)
        {
            project.UpsertStatus(
                status.ExternalId,
                status.Name,
                status.Category,
                status.Position,
                status.InWorkflow,
                StatusRoleSuggester.Suggest(status.Category, status.Name),
                now);
        }

        projects.Add(project);
        audit.Record(new AuditRecord(
            AuditActions.ProjectCreated,
            project.Id,
            "project",
            project.Id.ToString(),
            new Dictionary<string, object?> { ["externalKey"] = project.ExternalKey }));

        return await dtos.CreateAsync(project, connection.Type, ct);
    }
}
