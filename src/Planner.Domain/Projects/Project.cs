using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>
/// A project of a tracker with its working calendar, forecast parameters and complexity mapping.
/// Members and statuses live inside the aggregate. The three versions drive recomputation and caching:
/// <see cref="MappingVersion"/> (status roles, calendar), <see cref="ComplexityMappingVersion"/>,
/// <see cref="IndexVersion"/> (anything that changes the history used for forecasts).
/// Methods that change nothing do not touch versions or <see cref="UpdatedAt"/> and return <c>false</c>.
/// </summary>
public sealed class Project : AggregateRoot
{
    private readonly List<ProjectMember> _members = [];
    private readonly List<ProjectStatus> _statuses = [];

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
        WorkCalendar = WorkCalendar.Default;
        ForecastParameters = ForecastParameters.Default;
        EligibilitySettings = EligibilitySettings.Default;
        ComplexityMapping = ComplexityMapping.Empty;
        MappingVersion = 1;
        ComplexityMappingVersion = 0;
        IndexVersion = 1;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid ConnectionId { get; private set; }

    public string ExternalId { get; private set; } = string.Empty;

    public string ExternalKey { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public WorkCalendar WorkCalendar { get; private set; } = WorkCalendar.Default;

    public ForecastParameters ForecastParameters { get; private set; } = ForecastParameters.Default;

    public EligibilitySettings EligibilitySettings { get; private set; } = EligibilitySettings.Default;

    public ComplexityMapping ComplexityMapping { get; private set; } = ComplexityMapping.Empty;

    public int ComplexityMappingVersion { get; private set; }

    /// <summary>Tracker-specific settings; reserved, no adapter uses them yet.</summary>
    public IReadOnlyDictionary<string, string> TrackerSettings { get; private set; } = new Dictionary<string, string>();

    public int MappingVersion { get; private set; }

    public int IndexVersion { get; private set; }

    public DateTimeOffset? SyncWatermark { get; private set; }

    public DateTimeOffset? LastFullSyncAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public IReadOnlyCollection<ProjectMember> Members => _members;

    public IReadOnlyCollection<ProjectStatus> Statuses => _statuses;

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

    public bool ChangeWorkCalendar(WorkCalendar calendar, DateTimeOffset now)
    {
        Guard.NotNull(calendar);
        if (WorkCalendar.Equals(calendar))
        {
            return false;
        }

        WorkCalendar = calendar;
        MappingVersion++;
        IndexVersion++;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Confirms the roles of the given statuses. Unknown ids are rejected before anything changes.
    /// Versions go up only when at least one role actually changed.
    /// </summary>
    public bool ApplyStatusRoles(IReadOnlyDictionary<Guid, StatusRole> roles, DateTimeOffset now)
    {
        Guard.NotNull(roles);

        var unknown = roles.Keys.Where(id => _statuses.All(status => status.Id != id)).ToArray();
        Guard.Against(unknown.Length > 0, $"Unknown status ids: {string.Join(", ", unknown)}.");

        var changed = false;
        foreach (var (statusId, role) in roles)
        {
            changed |= _statuses.Single(status => status.Id == statusId).Confirm(role);
        }

        if (!changed)
        {
            return false;
        }

        MappingVersion++;
        IndexVersion++;
        UpdatedAt = now;
        return true;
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

    /// <summary>
    /// Adds a status reported by the tracker (role = <paramref name="suggestedRole"/>, source auto) or refreshes an existing one
    /// (name, category, position, workflow flag; its role is never touched). Does not change any version.
    /// </summary>
    public ProjectStatus UpsertStatus(
        string externalStatusId,
        string name,
        TrackerCategory category,
        int? position,
        bool inWorkflow,
        StatusRole suggestedRole,
        DateTimeOffset now)
    {
        Guard.NotEmpty(externalStatusId);
        Guard.NotEmpty(name);

        var existing = _statuses.SingleOrDefault(status => status.ExternalStatusId == externalStatusId);
        if (existing is not null)
        {
            existing.UpdateFromTracker(name, category, position, inWorkflow);
            return existing;
        }

        var created = new ProjectStatus(Id, externalStatusId, name, category, suggestedRole, inWorkflow, position, now);
        _statuses.Add(created);
        return created;
    }

    /// <summary>
    /// Registers a status met in the history of an issue. A status the project does not know is added outside its workflow with the
    /// suggested role (source auto, to be confirmed by a team lead). A known one whose category is unknown learns the category the
    /// tracker has now reported; its role is never touched. Versions do not change. Returns whether anything changed.
    /// </summary>
    public bool RegisterStatusFromHistory(
        string externalStatusId,
        string name,
        TrackerCategory? knownCategory,
        StatusRole suggestedRole,
        DateTimeOffset now)
    {
        Guard.NotEmpty(externalStatusId);
        Guard.NotEmpty(name);

        var existing = _statuses.SingleOrDefault(status => status.ExternalStatusId == externalStatusId);
        if (existing is null)
        {
            _statuses.Add(new ProjectStatus(
                Id,
                externalStatusId,
                name,
                knownCategory ?? TrackerCategory.Unknown,
                suggestedRole,
                inWorkflow: false,
                position: null,
                now));
            return true;
        }

        return knownCategory is { } category
               && category != TrackerCategory.Unknown
               && existing.LearnCategory(category);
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
