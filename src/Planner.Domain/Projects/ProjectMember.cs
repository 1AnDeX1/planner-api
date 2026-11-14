namespace Planner.Domain.Projects;

/// <summary>Membership of a user in a project. Identified by <c>(ProjectId, UserId)</c>; it has no id of its own.</summary>
public sealed class ProjectMember
{
    private ProjectMember()
    {
    }

    internal ProjectMember(Guid projectId, Guid userId, ProjectRole role, Guid? addedByUserId, DateTimeOffset addedAt)
    {
        ProjectId = projectId;
        UserId = userId;
        Role = role;
        AddedByUserId = addedByUserId;
        AddedAt = addedAt;
    }

    public Guid ProjectId { get; private set; }

    public Guid UserId { get; private set; }

    public ProjectRole Role { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    public Guid? AddedByUserId { get; private set; }

    internal void ChangeRole(ProjectRole role) => Role = role;
}
