using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.IntegrationTests.Support;

/// <summary>A project with a number of real issues in the database, and builders of forecasts that refer to them.</summary>
internal sealed record PredictionWorld(IssueWorld World, IReadOnlyList<Issue> Issues, Guid AuthorId)
{
    public static readonly DateTimeOffset AsOf = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    // One cluster for the whole history: these tests are about what is stored, and the method has its own tests.
    public static readonly ForecastParameters Parameters = ForecastParameters.Default with { NCl = 1000, NMin = 5, AnalogsShown = 12 };

    public static readonly PredictionInput Input = new("Export of reports", "Large files", "bug", ["backend"], ["csv"], 300);

    public string ConnectionString => World.ConnectionString;

    public static async Task<PredictionWorld> CreateAsync(PostgresFixture postgres, int issueCount = 14)
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await using var db = world.OpenContext();

        var issues = Enumerable.Range(1, issueCount)
            .Select(i => world.NewIssue((10000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"SCRUM-{i}", $"Export report number {i}"))
            .ToList();
        db.Issues.AddRange(issues);
        var author = await TestData.AddUserAsync(db);
        await db.SaveChangesAsync();

        return new PredictionWorld(world, issues, author);
    }

    public HistorySnapshot Snapshot()
        => new(World.ProjectId, 1, [.. Issues.Select(Historical)]);

    public ForecastResult Run(IEnumerable<Guid>? excluded = null, int? estimate = 300, ForecastParameters? parameters = null)
    {
        var effective = parameters ?? Parameters;
        var request = new ForecastRequest(
            "bug",
            new HashSet<string>(["backend"], StringComparer.Ordinal),
            new HashSet<string>(["csv"], StringComparer.Ordinal),
            ["export", "report"],
            null,
            estimate,
            AsOf,
            (excluded ?? []).ToHashSet(),
            new HashSet<Guid>());

        return new ClusterForecastEngine().Run(request, ClusterModelBuilder.Build(Snapshot(), effective, AsOf, TextMode.Words), effective);
    }

    public Prediction NewPrediction(ForecastResult? result = null, UserActions? actions = null)
        => Prediction.Create(
            World.ProjectId,
            AuthorId,
            Input,
            Parameters,
            1,
            AsOf,
            result ?? Run(),
            actions ?? UserActions.None,
            AsOf);

    public async Task<Prediction> SaveNewPredictionAsync(ForecastResult? result = null, UserActions? actions = null)
    {
        await using var db = World.OpenContext();
        var prediction = NewPrediction(result, actions);
        db.Predictions.Add(prediction);
        await db.SaveChangesAsync();
        return prediction;
    }

    /// <summary>A plan of the author over forecasts (plan 16), in their order.</summary>
    public SprintPlan NewSprintPlan(string name, params Prediction[] forecasts)
        => SprintPlan.Create(
            World.ProjectId,
            AuthorId,
            name,
            new SprintPlanSettings(1_000, 0.85, 2_000),
            [.. forecasts.Select(Candidate)],
            AsOf);

    public static SprintCandidate Candidate(Prediction forecast)
        => new(
            forecast.Id,
            forecast.ProjectId,
            forecast.CreatedByUserId,
            forecast.Status,
            forecast.AbstainReason,
            forecast.SampleMinutes,
            forecast.UserEstimateMinutes,
            forecast.Confidence);

    public static HistoricalIssue Historical(Issue issue)
    {
        var features = issue.Features!;
        return new HistoricalIssue(
            issue.Id,
            issue.ExternalKey,
            FeatureNormalizer.NormalizeType(features.IssueType),
            new HashSet<string>(features.Labels, StringComparer.Ordinal),
            new HashSet<string>(features.Components, StringComparer.Ordinal),
            features.Tokens,
            features.Concepts,
            issue.CompletedAt!.Value,
            issue.TargetMinutes!.Value,
            issue.OriginalEstimateMinutes,
            issue.TargetSource!.Value);
    }

    public AppDbContext OpenContext() => World.OpenContext();
}
