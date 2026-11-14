using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>
/// A status of the project's workflow (or a historical one) and its role for active time.
/// Mapped by the tracker's status id, not by name. Changed only through <see cref="Project"/>.
/// </summary>
public sealed class ProjectStatus : Entity
{
    private ProjectStatus()
    {
    }

    internal ProjectStatus(
        Guid projectId,
        string externalStatusId,
        string name,
        TrackerCategory trackerCategory,
        StatusRole role,
        bool inWorkflow,
        int? position,
        DateTimeOffset firstSeenAt) : base(Ids.New())
    {
        ProjectId = projectId;
        ExternalStatusId = externalStatusId;
        Name = name;
        TrackerCategory = trackerCategory;
        Role = role;
        RoleSource = RoleSource.Auto;
        InWorkflow = inWorkflow;
        Position = position;
        FirstSeenAt = firstSeenAt;
    }

    public Guid ProjectId { get; private set; }

    public string ExternalStatusId { get; private set; } = string.Empty;

    /// <summary>The last known name.</summary>
    public string Name { get; private set; } = string.Empty;

    public TrackerCategory TrackerCategory { get; private set; }

    public StatusRole Role { get; private set; }

    public RoleSource RoleSource { get; private set; }

    public bool InWorkflow { get; private set; }

    public int? Position { get; private set; }

    public DateTimeOffset FirstSeenAt { get; private set; }

    /// <summary>Refreshes what the tracker reports; the role is deliberately left alone.</summary>
    internal void UpdateFromTracker(string name, TrackerCategory trackerCategory, int? position, bool inWorkflow)
    {
        Name = name;
        TrackerCategory = trackerCategory;
        Position = position;
        InWorkflow = inWorkflow;
    }

    /// <summary>Takes a category reported later for a status that had none; returns whether it was learned.</summary>
    internal bool LearnCategory(TrackerCategory category)
    {
        if (TrackerCategory != TrackerCategory.Unknown || category == TrackerCategory.Unknown)
        {
            return false;
        }

        TrackerCategory = category;
        return true;
    }

    /// <summary>Applies a team lead's decision; returns whether the role itself changed.</summary>
    internal bool Confirm(StatusRole role)
    {
        var changed = Role != role;
        Role = role;
        RoleSource = RoleSource.Confirmed;
        return changed;
    }
}
