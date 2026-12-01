using Planner.Domain.Common;
using Planner.Domain.Predictions;

namespace Planner.Domain.Sprints;

/// <summary>A task of a plan: a forecast at a place in the order of priority (docs/DATABASE.md, 4.14).</summary>
public sealed class SprintPlanItem
{
    /// <summary>For ORM materialization only.</summary>
    private SprintPlanItem()
    {
    }

    internal SprintPlanItem(Guid planId, Guid predictionId, int position)
    {
        PlanId = planId;
        PredictionId = predictionId;
        Position = position;
    }

    public Guid PlanId { get; private set; }

    public Guid PredictionId { get; private set; }

    /// <summary>From 1.</summary>
    public int Position { get; private set; }
}

/// <summary>
/// The plan of a sprint of one user: forecasts in the order of priority, a capacity and the computed answer. Private to its owner. The result
/// is always the one of the stored tasks and settings: every change calculates it again. It is not refreshed when a forecast changes; the plan
/// then says it is stale (<see cref="IsStale"/>) until it is calculated again.
/// </summary>
public sealed class SprintPlan : AggregateRoot
{
    private readonly List<SprintPlanItem> _items = [];

    /// <summary>For ORM materialization only.</summary>
    private SprintPlan()
    {
    }

    private SprintPlan(Guid id) : base(id)
    {
    }

    public Guid ProjectId { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public int CapacityMinutes { get; private set; }

    /// <summary>The chance of fitting the recommendation must reach (one of <see cref="SprintPlanRules.Confidences"/>).</summary>
    public double Confidence { get; private set; }

    public int Iterations { get; private set; }

    public long Seed { get; private set; }

    /// <summary>The hash of what the forecasts gave when the result was computed (column <c>params_hash</c>).</summary>
    public string InputHash { get; private set; } = string.Empty;

    public SprintPlanResult Result { get; private set; } = null!;

    public DateTimeOffset ComputedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyCollection<SprintPlanItem> Items => _items;

    /// <summary>The forecasts of the plan in the order of priority.</summary>
    public IReadOnlyList<Guid> ForecastIds => [.. _items.OrderBy(item => item.Position).Select(item => item.PredictionId)];

    public SprintPlanSettings Settings => new(CapacityMinutes, Confidence, Iterations);

    /// <param name="candidates">The forecasts in the order of priority: of this project and of this user, at least one with a sample.</param>
    public static SprintPlan Create(
        Guid projectId,
        Guid ownerUserId,
        string name,
        SprintPlanSettings settings,
        IReadOnlyList<SprintCandidate> candidates,
        DateTimeOffset now)
    {
        Guard.NotEmpty(projectId);
        Guard.NotEmpty(ownerUserId);

        var plan = new SprintPlan(Ids.New())
        {
            ProjectId = projectId,
            OwnerUserId = ownerUserId,
            Seed = SprintPlanRules.DefaultSeed,
            CreatedAt = Prediction.ToStoredPrecision(now),
        };
        plan.Apply(name, settings, candidates, now);
        return plan;
    }

    /// <summary>Replaces the name, the settings and the tasks, and calculates the result.</summary>
    public void Update(string name, SprintPlanSettings settings, IReadOnlyList<SprintCandidate> candidates, DateTimeOffset now)
        => Apply(name, settings, candidates, now);

    /// <summary>Calculates the result again from the current forecasts of the same tasks.</summary>
    public void Recompute(IReadOnlyList<SprintCandidate> candidates, DateTimeOffset now)
    {
        Guard.NotNull(candidates);
        Guard.Against(
            !candidates.Select(candidate => candidate.ForecastId).SequenceEqual(ForecastIds),
            "A recalculation is of the tasks of the plan, in their order.");

        Apply(Name, Settings, candidates, now);
    }

    /// <summary>Whether the forecasts have changed since the result was computed.</summary>
    public bool IsStale(IReadOnlyList<SprintCandidate> current)
        => !string.Equals(SprintComputation.InputHash(current), InputHash, StringComparison.Ordinal);

    private void Apply(string name, SprintPlanSettings settings, IReadOnlyList<SprintCandidate> candidates, DateTimeOffset now)
    {
        Guard.NotEmpty(name);
        Guard.Against(name.Length > SprintPlanRules.MaxNameLength, "The name of the plan is too long.");
        Guard.NotNull(settings);
        Guard.Against(settings.CapacityMinutes <= 0, "The capacity must be positive.");
        Guard.Against(!SprintPlanRules.Confidences.Contains(settings.Confidence), "The confidence is not one of the offered.");
        Guard.InRange(settings.Iterations, SprintPlanRules.MinIterations, SprintPlanRules.MaxIterations);
        Guard.NotNull(candidates);
        Guard.InRange(candidates.Count, 1, SprintPlanRules.MaxItems);
        Guard.Against(candidates.Select(candidate => candidate.ForecastId).Distinct().Count() != candidates.Count, "A forecast takes part once.");

        // Integrity of the plan (docs/DATABASE.md, 4.14): the database cannot say it, so the aggregate does.
        Guard.Against(
            candidates.Any(candidate => candidate.ProjectId != ProjectId || candidate.OwnerUserId != OwnerUserId),
            "Every task of a plan is a forecast of its owner in its project.");
        Guard.Against(!SprintComputation.HasForecastable(candidates), "No task of the plan can be forecast.");

        Name = name;
        CapacityMinutes = settings.CapacityMinutes;
        Confidence = settings.Confidence;
        Iterations = settings.Iterations;
        Result = SprintComputation.Compute(candidates, settings, Seed);
        InputHash = SprintComputation.InputHash(candidates);
        ComputedAt = Prediction.ToStoredPrecision(now);
        UpdatedAt = ComputedAt;

        // The rows are replaced only when the tasks or their order change; a recalculation or a rename keeps them.
        if (!candidates.Select(candidate => candidate.ForecastId).SequenceEqual(ForecastIds))
        {
            _items.Clear();
            _items.AddRange(candidates.Select((candidate, index) => new SprintPlanItem(Id, candidate.ForecastId, index + 1)));
        }
    }
}
