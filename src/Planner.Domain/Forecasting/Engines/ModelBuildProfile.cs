namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// An optional recorder of where the time of <see cref="ClusterModelBuilder.Build(Model.HistorySnapshot, Projects.ForecastParameters, DateTimeOffset, Model.TextMode, ModelBuildProfile?)"/>
/// goes (phases, in the units of the clock the caller gives). The domain has no clock of its own: the caller passes the function that reads one
/// (a test passes <c>Stopwatch.GetTimestamp</c>), and without a profile nothing is measured. It records only totals per phase and never touches the result.
/// </summary>
public sealed class ModelBuildProfile
{
    public const string Vocabulary = "vocabulary and idf";
    public const string Vectorize = "vectorization";
    public const string SimilarityMatrix = "similarity matrix of the sample";
    public const string SelectK = "choice of K (k-means and silhouette for every K)";
    public const string FinalRun = "final clustering";

    private readonly Func<long> _clock;
    private readonly Dictionary<string, long> _ticks = [];

    public ModelBuildProfile(Func<long> clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Per phase: the total of the clock units spent in it.</summary>
    public IReadOnlyDictionary<string, long> Ticks => _ticks;

    internal long Start() => _clock();

    internal void Stop(string phase, long started) => _ticks[phase] = _ticks.GetValueOrDefault(phase) + (_clock() - started);
}
