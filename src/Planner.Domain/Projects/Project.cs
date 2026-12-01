using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>
/// A project of a tracker with its forecast parameters and complexity mapping. Members live inside the aggregate. Two versions drive
/// recomputation and caching: <see cref="ComplexityMappingVersion"/> and <see cref="IndexVersion"/> (anything that changes the history
/// used for forecasts). Methods that change nothing do not touch versions or <see cref="UpdatedAt"/> and return <c>false</c>.
/// There are no statuses, status roles or working calendar (plan 13, ADR 0014): the target time of an issue is its logged time or estimate.
/// </summary>
public sealed class Project : AggregateRoot
{
    /// <summary>The length of a working day shown by default, in minutes (8 hours).</summary>
    public const int DefaultWorkDayMinutes = 480;

    public const int MaxWorkDayMinutes = 1440;

    private readonly List<ProjectMember> _members = [];

    private Project()
    {
    }

    private Project(
        Guid id,
        Guid connectionId,
        string externalId,
        string externalKey,
        string name,
        DateTimeOffset now) : base(id)
    {
        ConnectionId = connectionId;
        ExternalId = externalId;
        ExternalKey = externalKey;
        Name = name;
        WorkDayMinutes = DefaultWorkDayMinutes;
        ForecastParameters = ForecastParameters.Default;
        EligibilitySettings = EligibilitySettings.Default;
        ComplexityMapping = ComplexityMapping.Empty;
        ComplexityMappingVersion = 0;
        IndexVersion = 1;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid ConnectionId { get; private set; }

    public string ExternalId { get; private set; } = string.Empty;

    public string ExternalKey { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>The length of a working day in minutes. Only for showing minutes as days; nothing is computed from it.</summary>
    public int WorkDayMinutes { get; private set; } = DefaultWorkDayMinutes;

    public ForecastParameters ForecastParameters { get; private set; } = ForecastParameters.Default;

    public EligibilitySettings EligibilitySettings { get; private set; } = EligibilitySettings.Default;

    public ComplexityMapping ComplexityMapping { get; private set; } = ComplexityMapping.Empty;

    public int ComplexityMappingVersion { get; private set; }

    /// <summary>Tracker-specific settings; reserved, no adapter uses them yet.</summary>
    public IReadOnlyDictionary<string, string> TrackerSettings { get; private set; } = new Dictionary<string, string>();

    public int IndexVersion { get; private set; }

    /// <summary>How often the schedule imports the project; set by a team lead.</summary>
    public AutoSyncMode AutoSyncMode { get; private set; }

    public DateTimeOffset? SyncWatermark { get; private set; }

    public DateTimeOffset? LastFullSyncAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public IReadOnlyCollection<ProjectMember> Members => _members;

    /// <summary>Creates a project with default settings; the author becomes its team lead.</summary>
    public static Project Create(
        Guid connectionId,
        string externalId,
        string externalKey,
        string name,
        Guid authorUserId,
        DateTimeOffset now)
    {
        Guard.NotEmpty(connectionId);
        Guard.NotEmpty(externalId);
        Guard.NotEmpty(externalKey);
        Guard.NotEmpty(name);
        Guard.NotEmpty(authorUserId);

        var project = new Project(Ids.New(), connectionId, externalId.Trim(), externalKey.Trim(), name.Trim(), now);
        project._members.Add(new ProjectMember(project.Id, authorUserId, ProjectRole.TeamLead, authorUserId, now));
        return project;
    }

    public bool ChangeComplexityMapping(ComplexityMapping mapping, DateTimeOffset now)
    {
        Guard.NotNull(mapping);
        if (ComplexityMapping.Equals(mapping))
        {
            return false;
        }

        ComplexityMapping = mapping;
        ComplexityMappingVersion++;
        IndexVersion++;
        UpdatedAt = now;
        return true;
    }

    public bool ChangeForecastParameters(ForecastParameters parameters, DateTimeOffset now)
    {
        Guard.NotNull(parameters);
        var violations = parameters.Validate();
        Guard.Against(
            violations.Count > 0,
            "Invalid forecast parameters: " + string.Join(", ", violations.Select(v => $"{v.Field}={v.Code}")));

        if (ForecastParameters.Equals(parameters))
        {
            return false;
        }

        ForecastParameters = parameters;
        IndexVersion++;
        UpdatedAt = now;
        return true;
    }

    /// <summary>The schedule changes nothing in the history, so no version moves.</summary>
    public bool ChangeAutoSyncMode(AutoSyncMode mode, DateTimeOffset now)
    {
        Guard.Against(!Enum.IsDefined(mode), "Unknown mode of the schedule.");
        if (AutoSyncMode == mode)
        {
            return false;
        }

        AutoSyncMode = mode;
        UpdatedAt = now;
        return true;
    }

    /// <summary>A full import has finished: remembers when and up to which tracker update time everything is known.</summary>
    public void CompleteFullSync(DateTimeOffset now, DateTimeOffset? watermark)
    {
        LastFullSyncAt = now.ToUniversalTime();
        AdvanceSyncWatermark(watermark, now);
        UpdatedAt = now;
    }

    /// <summary>Moves the watermark forward (never back).</summary>
    public void AdvanceSyncWatermark(DateTimeOffset? watermark, DateTimeOffset now)
    {
        if (watermark is not { } value)
        {
            return;
        }

        var utc = value.ToUniversalTime();
        if (SyncWatermark is null || utc > SyncWatermark)
        {
            SyncWatermark = utc;
            UpdatedAt = now;
        }
    }

    public void SetTrackerSettings(IReadOnlyDictionary<string, string> settings)
    {
        Guard.NotNull(settings);
        TrackerSettings = new Dictionary<string, string>(settings);
    }

    /// <summary>Called by import and recomputation: the history used for forecasts has changed.</summary>
    public void BumpIndexVersion(DateTimeOffset now)
    {
        IndexVersion++;
        UpdatedAt = now;
    }

    public void AddMember(Guid userId, ProjectRole role, Guid addedByUserId, DateTimeOffset now)
    {
        Guard.NotEmpty(userId);
        Guard.Against(_members.Any(member => member.UserId == userId), "The user is already a member of the project.");
        _members.Add(new ProjectMember(Id, userId, role, addedByUserId, now));
    }

    public bool ChangeMemberRole(Guid userId, ProjectRole role)
    {
        var member = FindMember(userId);
        if (member.Role == role)
        {
            return false;
        }

        Guard.Against(
            member.Role == ProjectRole.TeamLead && role != ProjectRole.TeamLead && IsLastTeamLead(member),
            "A project must keep at least one team lead.");

        member.ChangeRole(role);
        return true;
    }

    public void RemoveMember(Guid userId)
    {
        var member = FindMember(userId);
        Guard.Against(IsLastTeamLead(member), "A project must keep at least one team lead.");
        _members.Remove(member);
    }

    private ProjectMember FindMember(Guid userId)
        => _members.SingleOrDefault(member => member.UserId == userId)
           ?? throw new DomainException("The user is not a member of the project.");

    private bool IsLastTeamLead(ProjectMember member)
        => member.Role == ProjectRole.TeamLead
           && _members.Count(other => other.Role == ProjectRole.TeamLead) == 1;
}
