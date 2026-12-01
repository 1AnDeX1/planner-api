using System.Security.Cryptography;
using System.Text;
using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Sprints;
using Planner.Domain.Issues;
using Planner.Domain.Sprints;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>A made-up sprint: distinct tasks of one forecast month, every one with a forecast.</summary>
internal sealed record SprintBatch(DateTimeOffset Month, IReadOnlyList<QualityRow> Tasks);

/// <summary>The simulated sum of a batch against what its tasks took.</summary>
/// <param name="NaiveSumP50">The medians of the tasks added up, which is not a percentile of the sum.</param>
internal sealed record SprintOutcome(int P15, int P50, int P85, long Actual, long NaiveSumP50)
{
    public bool InRange => P15 <= Actual && Actual <= P85;

    public bool AtMostP50 => Actual <= P50;

    public bool AtMostP85 => Actual <= P85;

    public bool AtMostNaive => Actual <= NaiveSumP50;

    public double RatioToP50 => (double)Actual / P50;

    public double RatioToNaive => (double)Actual / NaiveSumP50;
}

/// <summary>
/// The reliability of the sum of plan 16 (docs/quality.md): batches of the forecasts of the rolling origin, the sum of every batch simulated by
/// <see cref="SprintSumSimulator"/> with the default iterations and seed of a sprint plan.
/// </summary>
internal static class SprintSumEvaluation
{
    public static readonly int[] Sizes = [5, 8, 10];

    public const int RandomBatches = 300;

    public const ulong BatchSeed = 19;

    /// <summary>
    /// <paramref name="count"/> batches of <paramref name="size"/> tasks. Only months with at least <paramref name="size"/> forecasts take part;
    /// batch <c>b</c> belongs to month <c>b mod M</c> of them, in the order of time (so every month gets the same number, give or take one). Its tasks
    /// are drawn from the forecasts of that month without repeats (a partial Fisher-Yates shuffle); batches may share tasks. One generator per size.
    /// </summary>
    public static List<SprintBatch> Random(IEnumerable<QualityRow> rows, int size, int count = RandomBatches, ulong seed = BatchSeed)
    {
        var months = MonthsWithAtLeast(rows, size);
        var batches = new List<SprintBatch>(count);
        if (months.Count == 0)
        {
            return batches;
        }

        var random = new DeterministicRandom(DeterministicRandom.Derive(seed, "sprint-batches", size));
        for (var b = 0; b < count; b++)
        {
            var month = months[b % months.Count];
            var pool = month.ToArray();
            for (var i = 0; i < size; i++)
            {
                var j = i + random.NextInt(pool.Length - i);
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }

            batches.Add(new SprintBatch(month[0].Month, pool[..size]));
        }

        return batches;
    }

    /// <summary>The forecasts of every month cut, in their order (completion time, key), into consecutive blocks of <paramref name="size"/>; a shorter rest is dropped.</summary>
    public static List<SprintBatch> Sequential(IEnumerable<QualityRow> rows, int size)
        => [.. MonthsWithAtLeast(rows, size)
            .SelectMany(month => month.Chunk(size).Where(chunk => chunk.Length == size).Select(chunk => new SprintBatch(chunk[0].Month, chunk)))];

    /// <summary>The forecasts whose actual time was logged (not an estimate standing for it): the pool of the batches "of logged tasks".</summary>
    public static IEnumerable<QualityRow> Logged(IEnumerable<QualityRow> rows) => rows.Where(r => r.Source == TargetSource.Worklog);

    /// <summary>The batches already made in which every task has a logged time.</summary>
    public static List<SprintBatch> AllLogged(IEnumerable<SprintBatch> batches)
        => [.. batches.Where(batch => batch.Tasks.All(task => task.Source == TargetSource.Worklog))];

    public static SprintOutcome Evaluate(SprintBatch batch)
    {
        var sum = SprintSumSimulator.Run(new SumRequest(
            [.. batch.Tasks.Select(task => new SumItem(ForecastIdOf(task.Key), task.Sample!))],
            CapacityMinutes: 1, // the chance of fitting is not read here, so the capacity says nothing
            SprintPlanRules.DefaultConfidence,
            SprintPlanRules.DefaultIterations,
            SprintPlanRules.DefaultSeed));

        return new SprintOutcome(
            sum.Total.P15Minutes,
            sum.Total.P50Minutes,
            sum.Total.P85Minutes,
            batch.Tasks.Sum(task => (long)task.Actual),
            batch.Tasks.Sum(task => (long)task.P50));
    }

    /// <summary>
    /// The id that seeds the stream of a task. It comes from the key of the issue, because the ids of issues are new at every import and the
    /// numbers of a run must be the same from run to run.
    /// </summary>
    public static Guid ForecastIdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    // The forecasts (not the refusals) of every month that has enough of them, months in the order of time, tasks in the order given.
    private static List<QualityRow[]> MonthsWithAtLeast(IEnumerable<QualityRow> rows, int size)
        => [.. rows.Where(r => !r.Refused && r.Sample is { Count: > 0 })
            .GroupBy(r => r.Month)
            .OrderBy(g => g.Key)
            .Select(g => g.ToArray())
            .Where(g => g.Length >= size)];
}
