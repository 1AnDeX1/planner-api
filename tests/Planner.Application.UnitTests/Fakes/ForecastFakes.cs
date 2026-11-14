using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Issues;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>The real primitive engine that remembers how it was called.</summary>
internal sealed class CountingEngine(IForecastEngine inner) : IForecastEngine
{
    public int Calls { get; private set; }

    public ForecastRequest? LastRequest { get; private set; }

    public ForecastParameters? LastParameters { get; private set; }

    public ForecastResult Run(ForecastRequest request, HistorySnapshot history, ForecastParameters parameters)
    {
        Calls++;
        LastRequest = request;
        LastParameters = parameters;
        return inner.Run(request, history, parameters);
    }
}

internal sealed class FakeHistoryProvider : IHistoryProvider
{
    public HistorySnapshot Snapshot { get; set; } = new(Guid.Empty, 1, []);

    public int Calls { get; private set; }

    public Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Snapshot);
    }
}

internal sealed class InMemoryPredictionRepository : IPredictionRepository
{
    public List<Prediction> Items { get; } = [];

    public List<IReadOnlyCollection<PredictionAnalog>> Replacements { get; } = [];

    public Task<Prediction?> GetOwnedAsync(Guid projectId, Guid predictionId, Guid userId, bool track, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(p => p.Id == predictionId && p.ProjectId == projectId && p.CreatedByUserId == userId));

    public void Add(Prediction prediction) => Items.Add(prediction);

    public Task ReplaceAnalogsAsync(Guid predictionId, IReadOnlyCollection<PredictionAnalog> analogs, CancellationToken ct)
    {
        Replacements.Add(analogs);
        return Task.CompletedTask;
    }
}

internal sealed class FakePredictionQueries(InMemoryPredictionRepository predictions) : IPredictionQueries
{
    public Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var own = predictions.Items
            .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId)
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .ToArray();

        var items = own.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new ForecastListItemDto(
                p.Id, p.Title, p.CreatedAt, p.Revision, p.Status, p.P15Minutes, p.P50Minutes, p.P85Minutes,
                p.Confidence, p.RiskLevel, p.UserEstimateMinutes, p.LinkedExternalKey, p.ActualActiveMinutes, p.WithinRange))
            .ToArray();
        return Task.FromResult(new PagedResult<ForecastListItemDto>(items, page, pageSize, own.Length));
    }
}

/// <summary>Issues known by the id of a history snapshot; remembers what a search asked for.</summary>
internal sealed class FakeIssueQueries(FakeHistoryProvider history) : IIssueQueries
{
    public string? LastQuery { get; private set; }

    public int? LastLimit { get; private set; }

    public HashSet<Guid> Unusable { get; } = [];

    /// <summary>The imported issues linking can find, by key; the test fills it.</summary>
    public Dictionary<string, IssueLinkTarget> Stored { get; } = new(StringComparer.Ordinal);

    public List<string> KeysLookedUp { get; } = [];

    public Task<IssueLinkTarget?> FindByKeyAsync(Guid projectId, string issueKey, CancellationToken ct)
    {
        KeysLookedUp.Add(issueKey);
        return Task.FromResult(Stored.GetValueOrDefault(issueKey));
    }

    public Task<IReadOnlyDictionary<Guid, IssueDisplay>> GetDisplayAsync(Guid projectId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var shown = history.Snapshot.Issues.Where(i => ids.Contains(i.Id)).ToDictionary(
            i => i.Id,
            i => new IssueDisplay(i.Key, $"Title of {i.Key}", $"https://tracker.test/browse/{i.Key}", i.IssueType ?? string.Empty));

        // The imported issues that linking found (they need not be usable, so they are not in the history).
        foreach (var (key, target) in Stored.Where(pair => ids.Contains(pair.Value.Id)))
        {
            shown[target.Id] = new IssueDisplay(key, $"Title of {key}", $"https://tracker.test/browse/{key}", "Task");
        }

        return Task.FromResult<IReadOnlyDictionary<Guid, IssueDisplay>>(shown);
    }

    public Task<IReadOnlyList<IssueSearchItemDto>> SearchEligibleAsync(Guid projectId, string q, int limit, CancellationToken ct)
    {
        LastQuery = q;
        LastLimit = limit;
        return Task.FromResult<IReadOnlyList<IssueSearchItemDto>>([]);
    }

    public Task<IssueDetailsDto?> GetDetailsAsync(Guid projectId, Guid issueId, CancellationToken ct)
    {
        var issue = history.Snapshot.Find(issueId);
        if (issue is null || Unusable.Contains(issueId))
        {
            return Task.FromResult<IssueDetailsDto?>(null);
        }

        return Task.FromResult<IssueDetailsDto?>(new IssueDetailsDto(
            issue.Id, issue.Key, $"Title of {issue.Key}", string.Empty, false, issue.IssueType ?? string.Empty, null, [], [],
            issue.Complexity, null, issue.OriginalEstimateMinutes, issue.ActiveMinutes, 1, false, issue.CompletedAt, issue.CompletedAt,
            $"https://tracker.test/browse/{issue.Key}", null, []));
    }
}

/// <summary>A unit of work whose commit always loses the race for the optimistic concurrency token.</summary>
internal sealed class ConflictingUnitOfWork : IUnitOfWork
{
    public async Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
    {
        var result = await work(ct);
        return result.IsFailure ? result : Error.Conflict(CommonErrors.ConcurrencyConflictCode);
    }

    public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

    public void OnCommitted(Func<CancellationToken, Task> action)
    {
    }
}

/// <summary>
/// A project with a team lead (the signed-in user of the <see cref="TrackerWorld"/>), a history the test sets, and the handlers of the
/// forecast use cases as any member of the project would get them.
/// </summary>
internal sealed class ForecastWorld
{
    public static readonly DateTimeOffset HistoryEnd = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public ForecastWorld(int historySize = 30)
    {
        World = new TrackerWorld();
        Project = World.AddProject(World.AddConnection());
        History = new FakeHistoryProvider();
        SetHistory(MakeHistory(historySize));
        Engine = new CountingEngine(new SimpleForecastEngine(SimpleEngineSettings.Default));
        Issues = new FakeIssueQueries(History);
        Mapper = new ForecastDtoMapper(Issues);
        Queries = new FakePredictionQueries(Predictions);
    }

    public TrackerWorld World { get; }

    public Project Project { get; }

    public FakeHistoryProvider History { get; }

    public CountingEngine Engine { get; }

    public FakeIssueQueries Issues { get; }

    public ForecastDtoMapper Mapper { get; }

    public InMemoryPredictionRepository Predictions { get; } = new();

    public FakePredictionQueries Queries { get; }

    public Guid TeamLead => World.UserId;

    public static IReadOnlyList<HistoricalIssue> MakeHistory(int count)
        => [.. Enumerable.Range(0, count).Select(i => new HistoricalIssue(
            new Guid(i + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
            $"P-{i + 1:000}",
            "story",
            new HashSet<string>(["excel"], StringComparer.Ordinal),
            new HashSet<string>(["export"], StringComparer.Ordinal),
            5,
            new HashSet<string>(["export", "report", $"w{i}"], StringComparer.Ordinal),
            HistoryEnd.AddDays(-(i + 2)),
            200 + (i * 10),
            180 + i))];

    public void SetHistory(IEnumerable<HistoricalIssue> issues, int indexVersion = 1)
        => History.Snapshot = new HistorySnapshot(Project.Id, indexVersion, [.. issues]);

    /// <summary>Adds a member with the role and returns their user id.</summary>
    public Guid AddMember(ProjectRole role)
    {
        var userId = Guid.NewGuid();
        Project.AddMember(userId, role, TeamLead, World.Time.GetUtcNow());
        return userId;
    }

    public CreateForecastHandler Create(Guid? userId = null)
        => new(AccessOf(userId), World.ProjectQueries, History, Engine, Predictions, Mapper, World.Audit, World.Time);

    public RecalculateForecastHandler Recalculate(Guid? userId = null, IUnitOfWork? unitOfWork = null)
        => new(AccessOf(userId), Predictions, History, Engine, Mapper, World.Audit, unitOfWork ?? World.UnitOfWork, World.Time);

    public ProjectTrackerResolver Resolver => new(World.ProjectQueries, World.Connections, World.Adapters, World.Infos);

    public LinkForecastHandler Link(Guid? userId = null, IUnitOfWork? unitOfWork = null)
        => new(AccessOf(userId), World.ProjectQueries, Predictions, Issues, Resolver, Mapper, World.Audit, unitOfWork ?? World.UnitOfWork, World.Time);

    public UnlinkForecastHandler Unlink(Guid? userId = null)
        => new(AccessOf(userId), Predictions, Mapper, World.Audit, World.UnitOfWork, World.Time);

    public GetForecastHandler Get(Guid? userId = null)
        => new(AccessOf(userId), Predictions, Mapper);

    public ListForecastsHandler List(Guid? userId = null)
        => new(AccessOf(userId), Queries);

    public SearchIssuesHandler Search(Guid? userId = null)
        => new(AccessOf(userId), Issues);

    public GetIssueHandler GetIssue(Guid? userId = null)
        => new(AccessOf(userId), Issues);

    public static CreateForecastCommand NewForecast(Guid projectId, string title = "Export reports to Excel for large projects")
        => new(projectId, title, "Reports time out", " Story ", ["Export"], ["excel"], 5, 300);

    private FakeProjectAccess AccessOf(Guid? userId)
        => new(new FakeCurrentUser(userId ?? TeamLead), InMemoryProjects);

    private InMemoryProjectRepository InMemoryProjects => World.Projects;
}

/// <summary>Answers from the numbers a test sets; remembers who it was asked about, so that a test can see the user came from the token.</summary>
internal sealed class FakeAccuracyQueries : IAccuracyQueries
{
    public bool Linked { get; set; }

    public EstimateSample Estimates { get; set; } = new(0, null, 0);

    public ForecastSample Forecasts { get; set; } = new(0, 0, null);

    public IReadOnlyList<TrustGroupRow> TrustRows { get; set; } = [];

    public IReadOnlyList<EstimationGroupRow> EstimationRows { get; set; } = [];

    public List<Guid> UsersAsked { get; } = [];

    public DateTimeOffset? TrustFrom { get; private set; }

    public DateTimeOffset? TrustTo { get; private set; }

    public EstimationGrouping? Grouping { get; private set; }

    public Task<bool> HasTrackerLinkAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
    {
        UsersAsked.Add(currentUserId);
        return Task.FromResult(Linked);
    }

    public Task<EstimateSample> GetOwnEstimatesAsync(Guid projectId, Guid currentUserId, decimal factor, CancellationToken ct)
    {
        UsersAsked.Add(currentUserId);
        return Task.FromResult(Estimates);
    }

    public Task<ForecastSample> GetOwnForecastsAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
    {
        UsersAsked.Add(currentUserId);
        return Task.FromResult(Forecasts);
    }

    public int? TrustMinAuthors { get; private set; }

    public Task<IReadOnlyList<TrustGroupRow>> GetTrustGroupsAsync(Guid projectId, DateTimeOffset from, DateTimeOffset to, int minAuthors, CancellationToken ct)
    {
        TrustFrom = from;
        TrustTo = to;
        TrustMinAuthors = minAuthors;
        return Task.FromResult(TrustRows);
    }

    public Task<IReadOnlyList<EstimationGroupRow>> GetEstimationGroupsAsync(Guid projectId, EstimationGrouping grouping, decimal factor, CancellationToken ct)
    {
        Grouping = grouping;
        return Task.FromResult(EstimationRows);
    }
}

internal sealed class FakeTrackerLinkQueries(InMemoryTrackerPersonRepository people, InMemoryProjectRepository projects) : ITrackerLinkQueries
{
    public Task<bool> HasLinkAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => Task.FromResult(people.Items.Any(person => person.ConnectionId == connectionId && person.LinkedUserId == userId));

    public Task<IReadOnlyList<Guid>> ListLinkedMemberIdsAsync(Guid projectId, CancellationToken ct)
    {
        var project = projects.Items.Single(p => p.Id == projectId);
        IReadOnlyList<Guid> ids =
        [
            .. project.Members
                .Select(member => member.UserId)
                .Where(userId => people.Items.Any(person => person.ConnectionId == project.ConnectionId && person.LinkedUserId == userId)),
        ];
        return Task.FromResult(ids);
    }
}
