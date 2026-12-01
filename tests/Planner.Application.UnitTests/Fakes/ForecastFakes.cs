using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Issues;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>The real cluster engine that remembers how it was called.</summary>
internal sealed class CountingEngine : IForecastEngine
{
    private readonly IForecastEngine _inner;

    public CountingEngine(IForecastEngine inner)
    {
        _inner = inner;
    }

    public int Calls { get; private set; }

    public ForecastRequest? LastRequest { get; private set; }

    public ForecastParameters? LastParameters { get; private set; }

    public ClusterModel? LastModel { get; private set; }

    public ForecastResult Run(ForecastRequest request, ClusterModel model, ForecastParameters parameters)
    {
        Calls++;
        LastRequest = request;
        LastParameters = parameters;
        LastModel = model;
        return _inner.Run(request, model, parameters);
    }

    public ForecastResult RunHistorical(ForecastRequest request, ClusterModel model, ForecastParameters parameters)
        => _inner.RunHistorical(request, model, parameters);
}

/// <summary>Builds the model every time (no cache) and remembers how it was asked.</summary>
internal sealed class FakeModelProvider : IForecastModelProvider
{
    public int Calls { get; private set; }

    public List<TextMode> ModesAsked { get; } = [];

    public Task<ClusterModel> GetAsync(HistorySnapshot history, ForecastParameters parameters, TextMode mode, DateTimeOffset asOf, CancellationToken ct)
    {
        Calls++;
        ModesAsked.Add(mode);
        return Task.FromResult(ClusterModelBuilder.Build(history, parameters, asOf, mode, cancellationToken: ct));
    }
}

/// <summary>The service that extracts concepts, answering what a test says; it remembers how often and with what it was asked.</summary>
internal sealed class FakeConceptExtractor : ITextConceptExtractor
{
    public bool IsConfigured { get; set; }

    public string Version { get; set; } = "concepts-test";

    public int Calls { get; private set; }

    public List<IReadOnlyList<ConceptSource>> Asked { get; } = [];

    /// <summary>What the service answers; by default the same two concepts for every task.</summary>
    public Func<IReadOnlyList<ConceptSource>, ConceptExtraction> Answer { get; set; }
        = tasks => new ConceptExtraction(tasks.ToDictionary(task => task.Id, task => (IReadOnlyList<string>)["export", "report"]), null);

    public Task<ConceptExtraction> ExtractAsync(IReadOnlyList<ConceptSource> tasks, CancellationToken ct)
    {
        Calls++;
        Asked.Add(tasks);
        return Task.FromResult(Answer(tasks));
    }
}

internal sealed class FakeHistoryProvider : IHistoryProvider
{
    public HistorySnapshot Snapshot { get; set; } = new(Guid.Empty, 1, []);

    public int Calls { get; private set; }

    /// <summary>The history of the final variant (plan 20); the history at creation when it is not set.</summary>
    public HistorySnapshot? FinalSnapshot { get; set; }

    public List<FeatureVariant> Variants { get; } = [];

    public Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct) => GetAsync(projectId, FeatureVariant.Creation, ct);

    public Task<HistorySnapshot> GetAsync(Guid projectId, FeatureVariant variant, CancellationToken ct)
    {
        Calls++;
        Variants.Add(variant);
        return Task.FromResult(variant == FeatureVariant.Final ? FinalSnapshot ?? Snapshot : Snapshot);
    }
}

/// <summary>Remembers which projects were asked to have their concepts extracted.</summary>
internal sealed class FakeConceptIndexScheduler : IConceptIndexScheduler
{
    public List<Guid> Requested { get; } = [];

    public void Request(Guid projectId) => Requested.Add(projectId);
}

/// <summary>Remembers which projects were asked to have their cluster model built in the background.</summary>
internal sealed class FakeForecastModelWarmer : IForecastModelWarmer
{
    public List<Guid> Requested { get; } = [];

    public void Request(Guid projectId) => Requested.Add(projectId);
}

/// <summary>Answers the counts a test sets.</summary>
internal sealed class FakeConceptIndexStore : IConceptIndexStore
{
    public ConceptIndexCounts Counts { get; set; } = new(0, 0);

    public Task<ConceptIndexCounts> CountAsync(Guid projectId, string version, CancellationToken ct) => Task.FromResult(Counts);

    public Task<IReadOnlyList<ConceptCandidate>> ListMissingAsync(Guid projectId, string version, int take, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ConceptCandidate>>([]);

    public Task SaveAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct)
        => Task.CompletedTask;

    public Task<int> CopyFinalFromCreationAsync(Guid projectId, string version, DateTimeOffset now, CancellationToken ct) => Task.FromResult(0);

    public Task<IReadOnlyList<ConceptCandidate>> ListMissingFinalAsync(Guid projectId, string version, int take, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ConceptCandidate>>([]);

    public Task SaveFinalAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct)
        => Task.CompletedTask;
}

internal sealed class InMemoryPredictionRepository : IPredictionRepository
{
    public List<Prediction> Items { get; } = [];

    public List<IReadOnlyCollection<PredictionAnalog>> Replacements { get; } = [];

    public Task<Prediction?> GetOwnedAsync(Guid projectId, Guid predictionId, Guid userId, bool track, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(p => p.Id == predictionId && p.ProjectId == projectId && p.CreatedByUserId == userId));

    public Task<IReadOnlyList<LinkedForecastRef>> ListOwnedLinkedAsync(Guid projectId, Guid userId, string issueKey, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<LinkedForecastRef>>(
        [
            .. Items
                .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId && p.LinkedExternalKey == issueKey)
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.Id)
                .Select(p => new LinkedForecastRef(p.Id, p.ActualEffortMinutes)),
        ]);

    public void Add(Prediction prediction) => Items.Add(prediction);

    public Task ReplaceAnalogsAsync(Guid predictionId, IReadOnlyCollection<PredictionAnalog> analogs, CancellationToken ct)
    {
        Replacements.Add(analogs);
        return Task.CompletedTask;
    }
}

internal sealed class FakePredictionQueries : IPredictionQueries
{
    private readonly InMemoryPredictionRepository _predictions;

    public FakePredictionQueries(InMemoryPredictionRepository predictions)
    {
        _predictions = predictions;
    }

    /// <summary>What <see cref="ListOwnLinkedAsync"/> answers, by user.</summary>
    public Dictionary<Guid, IReadOnlyList<LinkedForecastRow>> Linked { get; } = [];

    public Task<IReadOnlyList<LinkedForecastRow>> ListOwnLinkedAsync(Guid projectId, Guid userId, CancellationToken ct)
        => Task.FromResult(Linked.TryGetValue(userId, out var rows) ? rows : []);

    /// <summary>What <see cref="ListForExportAsync"/> answers, and whom and what it was last asked about.</summary>
    public IReadOnlyList<ForecastExportRow> ExportRows { get; set; } = [];

    public (Guid ProjectId, Guid UserId, ForecastExportCriteria Criteria)? ExportAsked { get; private set; }

    public Task<IReadOnlyList<ForecastExportRow>> ListForExportAsync(
        Guid projectId, Guid userId, ForecastExportCriteria criteria, CancellationToken ct)
    {
        ExportAsked = (projectId, userId, criteria);
        return Task.FromResult(ExportRows);
    }

    public Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var own = _predictions.Items
            .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId)
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .ToArray();

        var items = own.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new ForecastListItemDto(
                p.Id, p.Title, p.CreatedAt, p.Revision, p.Status, p.P15Minutes, p.P50Minutes, p.P85Minutes,
                p.Confidence, p.RiskLevel, p.UserEstimateMinutes, p.LinkedExternalKey, p.ActualEffortMinutes,
                ActualAvailability.Evaluate(p.LinkedExternalKey is not null, p.ActualEffortMinutes is not null, null).Status, null, p.WithinRange))
            .ToArray();
        return Task.FromResult(new PagedResult<ForecastListItemDto>(items, page, pageSize, own.Length));
    }
}

/// <summary>Issues known by the id of a history snapshot; remembers what a search asked for.</summary>
internal sealed class FakeIssueQueries : IIssueQueries
{
    private readonly FakeHistoryProvider _history;

    public FakeIssueQueries(FakeHistoryProvider history)
    {
        _history = history;
    }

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
        var shown = _history.Snapshot.Issues.Where(i => ids.Contains(i.Id)).ToDictionary(
            i => i.Id,
            i => new IssueDisplay(i.Key, $"Title of {i.Key}", $"https://tracker.test/browse/{i.Key}", i.IssueType ?? string.Empty, new IssueActualState(true, true, false, i.TargetSource == TargetSource.Worklog ? i.TargetMinutes : null)));

        // The imported issues that linking found (they need not be usable, so they are not in the history).
        foreach (var (key, target) in Stored.Where(pair => ids.Contains(pair.Value.Id)))
        {
            shown[target.Id] = new IssueDisplay(
                key,
                $"Title of {key}",
                $"https://tracker.test/browse/{key}",
                "Task",
                new IssueActualState(target.CompletedAt is not null, target.IsEligible, target.DeletedInTracker, target.TargetSource == TargetSource.Worklog ? target.TargetMinutes : null));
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
        var issue = _history.Snapshot.Find(issueId);
        if (issue is null || Unusable.Contains(issueId))
        {
            return Task.FromResult<IssueDetailsDto?>(null);
        }

        return Task.FromResult<IssueDetailsDto?>(new IssueDetailsDto(
            issue.Id, issue.Key, $"Title of {issue.Key}", string.Empty, false, issue.IssueType ?? string.Empty, null, [], [],
            null, null, issue.OriginalEstimateMinutes, issue.TargetSource == TargetSource.Worklog ? issue.TargetMinutes : null, issue.TargetMinutes, issue.TargetSource, issue.CompletedAt, issue.CompletedAt,
            $"https://tracker.test/browse/{issue.Key}", null));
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
        Engine = new CountingEngine(new ClusterForecastEngine());
        Models = new FakeModelProvider();
        Extractor = new FakeConceptExtractor();
        Calculator = new ForecastCalculator(Models, Engine, Extractor);

        // One cluster for the whole history: the tests of the use cases are about the use cases, and the method has its own tests.
        Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000 }, World.Time.GetUtcNow());
        Issues = new FakeIssueQueries(History);
        Mapper = new ForecastDtoMapper(Issues);
        Queries = new FakePredictionQueries(Predictions);
    }

    public TrackerWorld World { get; }

    public Project Project { get; }

    public FakeHistoryProvider History { get; }

    public CountingEngine Engine { get; }

    public FakeModelProvider Models { get; }

    public FakeConceptExtractor Extractor { get; }

    public ForecastCalculator Calculator { get; }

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
            ["export", "report", $"w{i}"],
            null,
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
        => new(AccessOf(userId), Factory(), Mapper);

    public ForecastFactory Factory()
        => new(World.ProjectQueries, History, Calculator, Predictions, World.Audit, World.Time);

    public RecalculateForecastHandler Recalculate(Guid? userId = null, IUnitOfWork? unitOfWork = null)
        => new(AccessOf(userId), Predictions, History, Calculator, Mapper, World.Audit, unitOfWork ?? World.UnitOfWork, World.Time);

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
        => new(projectId, title, "Reports time out", " Story ", ["Export"], ["excel"], 300);

    private FakeProjectAccess AccessOf(Guid? userId)
        => new(new FakeCurrentUser(userId ?? TeamLead), InMemoryProjects);

    private InMemoryProjectRepository InMemoryProjects => World.Projects;
}

/// <summary>Answers from the numbers a test sets; remembers who it was asked about, so that a test can see the user came from the token.</summary>
internal sealed class FakeAccuracyQueries : IAccuracyQueries
{
    public bool Linked { get; set; }

    public EstimateSample Estimates { get; set; } = new(0, null, 0, 0);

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

    public EstimationGroupRow TeamRow { get; set; } = new(string.Empty, 0, 0, null, 0, 0);

    public IReadOnlyList<AccuracyPointDto> Points { get; set; } = [];

    public IReadOnlyList<ResolvedForecast> Resolved { get; set; } = [];

    public IReadOnlyList<IssueTime> IssueTimes { get; set; } = [];

    public IReadOnlyList<ForecastOutcome> Outcomes { get; set; } = [];

    /// <summary>The primary person of every issue a test knows; an issue that is not here has none.</summary>
    public Dictionary<Guid, Guid> PrimaryPersons { get; } = [];

    public Task<IReadOnlyList<AccuracyPointDto>> GetOwnForecastPointsAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
    {
        UsersAsked.Add(currentUserId);
        return Task.FromResult(Points);
    }

    public Task<IReadOnlyList<ResolvedForecast>> GetResolvedForecastsAsync(Guid projectId, CancellationToken ct) => Task.FromResult(Resolved);

    public Task<IReadOnlyList<IssueTime>> GetIssueTimesAsync(Guid projectId, CancellationToken ct) => Task.FromResult(IssueTimes);

    public Task<IReadOnlyList<ForecastOutcome>> GetForecastOutcomesAsync(Guid projectId, CancellationToken ct) => Task.FromResult(Outcomes);

    public Task<int> CountPrimaryPersonsAsync(Guid projectId, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
        => Task.FromResult(issueIds.Where(PrimaryPersons.ContainsKey).Select(id => PrimaryPersons[id]).Distinct().Count());

    public Task<EstimationGroupRow> GetTeamEstimatesAsync(Guid projectId, decimal factor, CancellationToken ct) => Task.FromResult(TeamRow);

    public Task<IReadOnlyList<EstimationGroupRow>> GetEstimationGroupsAsync(Guid projectId, EstimationGrouping grouping, decimal factor, CancellationToken ct)
    {
        Grouping = grouping;
        return Task.FromResult(EstimationRows);
    }
}

internal sealed class FakeTrackerLinkQueries : ITrackerLinkQueries
{
    private readonly InMemoryTrackerPersonRepository _people;
    private readonly InMemoryProjectRepository _projects;

    public FakeTrackerLinkQueries(InMemoryTrackerPersonRepository people, InMemoryProjectRepository projects)
    {
        _people = people;
        _projects = projects;
    }

    public Task<bool> HasLinkAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => Task.FromResult(_people.Items.Any(person => person.ConnectionId == connectionId && person.LinkedUserId == userId));

    public Task<IReadOnlyList<Guid>> ListLinkedMemberIdsAsync(Guid projectId, CancellationToken ct)
    {
        var project = _projects.Items.Single(p => p.Id == projectId);
        IReadOnlyList<Guid> ids =
        [
            .. project.Members
                .Select(member => member.UserId)
                .Where(userId => _people.Items.Any(person => person.ConnectionId == project.ConnectionId && person.LinkedUserId == userId)),
        ];
        return Task.FromResult(ids);
    }
}
