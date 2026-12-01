using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// Builds the <see cref="ClusterModel"/>: a pure, deterministic function of the history, the parameters, the moment of the forecast and the
/// requested way to compare text. The order of the issues in the snapshot does not matter (the issues are put in a fixed order first).
/// Uses only <c>alphaText</c>, <c>alphaLabels</c>, <c>alphaArea</c>, <c>nCl</c> and <c>seed</c> of the parameters.
/// A build of a large history takes seconds; it can be cancelled (it is then abandoned, with an <see cref="OperationCanceledException"/>).
/// The token only says whether to go on: it takes no part in any number of the model.
/// </summary>
public static class ClusterModelBuilder
{
    /// <summary>The model is in the mode <c>claude</c> only when at least this share of the usable issues has its concepts.</summary>
    public const double ConceptCoverageMin = 0.95;

    /// <summary>The number of issues of a type the number of clusters is chosen on.</summary>
    public const int SampleLimit = 1000;

    private const int FinalRunSalt = 1_000_000;

    public static ClusterModel Build(
        HistorySnapshot history,
        ForecastParameters parameters,
        DateTimeOffset asOf,
        TextMode requested,
        ModelBuildProfile? profile = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(parameters);
        cancellationToken.ThrowIfCancellationRequested();

        var parallel = new ParallelOptions { CancellationToken = cancellationToken };
        var phaseStart = profile?.Start() ?? 0;

        // Rule 9: only what was completed strictly before the moment of the forecast; a total order, so that nothing depends on the snapshot's.
        var usable = history.Issues
            .Where(issue => issue.CompletedAt < asOf && issue.TargetMinutes > 0)
            .OrderBy(issue => issue.Key, StringComparer.Ordinal)
            .ThenBy(issue => issue.Id)
            .ToList();

        var (mode, fallback) = ChooseMode(requested, usable);

        // The vocabularies and the inverse document frequencies come from all the usable issues of all the types.
        IReadOnlyList<string> TermsOf(HistoricalIssue issue)
            => mode == TextMode.Claude ? issue.Concepts ?? [] : issue.Tokens;

        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var issue in usable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var term in TermsOf(issue).Distinct(StringComparer.Ordinal))
            {
                documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
            }
        }

        var textVocabulary = new Vocabulary(documentFrequency.Keys);
        var idf = new double[textVocabulary.Size];
        for (var i = 0; i < idf.Length; i++)
        {
            idf[i] = BlockVectorizer.InverseDocumentFrequency(usable.Count, documentFrequency[textVocabulary.Terms[i]]);
        }

        var labelVocabulary = new Vocabulary(usable.SelectMany(issue => issue.Labels));
        var areaVocabulary = new Vocabulary(usable.SelectMany(issue => AreaPrefixes.Of(issue.Components)));

        var skeleton = new ClusterModel(
            mode,
            fallback,
            asOf,
            usable.Count == 0 ? null : usable.Max(issue => issue.CompletedAt),
            usable.Count,
            parameters.AlphaText,
            parameters.AlphaLabels,
            parameters.AlphaArea,
            textVocabulary,
            labelVocabulary,
            areaVocabulary,
            idf,
            new Dictionary<string, TypeModel>());

        profile?.Stop(ModelBuildProfile.Vocabulary, phaseStart);

        var dimension = skeleton.Dimension;
        var types = new SortedDictionary<string, TypeModel>(StringComparer.Ordinal);
        foreach (var group in usable.Where(issue => !string.IsNullOrEmpty(issue.IssueType)).GroupBy(issue => issue.IssueType!, StringComparer.Ordinal))
        {
            phaseStart = profile?.Start() ?? 0;
            // The vector of an issue depends on that issue and on the (read-only) vocabularies, so they are made in parallel, in their places.
            var members = group.ToArray();
            var made = new ModelIssue[members.Length];
            Parallel.For(0, members.Length, parallel, i =>
            {
                var issue = members[i];
                var (blocks, vector) = skeleton.Vectorize(
                    mode == TextMode.Claude ? [] : issue.Tokens,
                    mode == TextMode.Claude ? issue.Concepts ?? [] : null,
                    issue.Labels,
                    issue.Components);
                made[i] = new ModelIssue(issue, blocks, vector);
            });
            var issues = new List<ModelIssue>(made);

            profile?.Stop(ModelBuildProfile.Vectorize, phaseStart);

            types[group.Key] = BuildType(group.Key, issues, dimension, parameters, profile, cancellationToken);
        }

        return new ClusterModel(
            mode,
            fallback,
            asOf,
            skeleton.NewestCompletedAt,
            usable.Count,
            parameters.AlphaText,
            parameters.AlphaLabels,
            parameters.AlphaArea,
            textVocabulary,
            labelVocabulary,
            areaVocabulary,
            idf,
            types);
    }

    private static (TextMode Mode, TextFallbackReason? Fallback) ChooseMode(TextMode requested, List<HistoricalIssue> usable)
    {
        if (requested != TextMode.Claude)
        {
            return (TextMode.Words, null);
        }

        var withConcepts = usable.Count(issue => issue.Concepts is { Count: > 0 });
        return usable.Count > 0 && withConcepts >= ConceptCoverageMin * usable.Count
            ? (TextMode.Claude, null)
            : (TextMode.Words, TextFallbackReason.IndexIncomplete);
    }

    private static TypeModel BuildType(
        string type,
        List<ModelIssue> issues,
        int dimension,
        ForecastParameters parameters,
        ModelBuildProfile? profile,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clusterable = Enumerable.Range(0, issues.Count).Where(i => !issues[i].Vector.IsZero).ToArray();
        var vectors = clusterable.Select(i => issues[i].Vector).ToArray();
        var n = vectors.Length;
        var silhouettes = new SortedDictionary<int, double>();

        if (n == 0)
        {
            return new TypeModel(type, issues, [], silhouettes, []);
        }

        var maxK = (int)Math.Floor(Math.Sqrt(n / 2.0));
        if (n < parameters.NCl || maxK < 2)
        {
            var sum = new double[dimension];
            foreach (var vector in vectors)
            {
                vector.AddTo(sum);
            }

            var center = SparseVector.FromDense(sum).Normalized();
            return new TypeModel(type, issues, [new ModelCluster(0, center, clusterable)], silhouettes, []);
        }

        var phaseStart = profile?.Start() ?? 0;
        var seed = parameters.SeedToBits();
        var sampleIndices = SampleIndices(n, DeterministicRandom.Derive(seed, type, 0));
        var sample = sampleIndices.Select(i => vectors[i]).ToArray();
        var similarity = Silhouette.SimilarityMatrix(sample, cancellationToken);
        profile?.Stop(ModelBuildProfile.SimilarityMatrix, phaseStart);

        phaseStart = profile?.Start() ?? 0;
        // Every K is a run of its own: its own generator (derived from the seed, the type and K), the shared matrix only read. So the runs are
        // made in parallel and the scores put in their places; the choice below goes through them in the order of K, as a loop would.
        var lastK = Math.Min(maxK, sample.Length);
        var scores = new double[lastK + 1];
        Parallel.For(2, lastK + 1, new ParallelOptions { CancellationToken = cancellationToken }, k =>
        {
            var run = SphericalKMeans.Run(
                sample, dimension, k, new DeterministicRandom(DeterministicRandom.Derive(seed, type, k)), cancellationToken: cancellationToken);
            scores[k] = Silhouette.Mean(similarity, run.Assignments, k, cancellationToken);
        });

        var bestK = 2;
        var bestScore = double.NegativeInfinity;
        for (var k = 2; k <= lastK; k++)
        {
            var score = scores[k];
            silhouettes[k] = score;

            // On a tie the smaller K stays.
            if (score > bestScore)
            {
                bestScore = score;
                bestK = k;
            }
        }

        profile?.Stop(ModelBuildProfile.SelectK, phaseStart);

        phaseStart = profile?.Start() ?? 0;
        var final = SphericalKMeans.Run(
            vectors, dimension, bestK, new DeterministicRandom(DeterministicRandom.Derive(seed, type, FinalRunSalt + bestK)), cancellationToken: cancellationToken);
        var clusters = new List<ModelCluster>(bestK);
        for (var c = 0; c < bestK; c++)
        {
            var members = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (final.Assignments[i] == c)
                {
                    members.Add(clusterable[i]);
                }
            }

            clusters.Add(new ModelCluster(c, final.Centers[c], members));
        }

        profile?.Stop(ModelBuildProfile.FinalRun, phaseStart);

        return new TypeModel(type, issues, clusters, silhouettes, final.ObjectiveTrace);
    }

    // Up to SampleLimit of the n positions, chosen by a partial shuffle with the generator, in increasing order.
    private static int[] SampleIndices(int n, ulong seed)
    {
        if (n <= SampleLimit)
        {
            return [.. Enumerable.Range(0, n)];
        }

        var random = new DeterministicRandom(seed);
        var all = Enumerable.Range(0, n).ToArray();
        for (var i = 0; i < SampleLimit; i++)
        {
            var j = i + random.NextInt(n - i);
            (all[i], all[j]) = (all[j], all[i]);
        }

        var chosen = all[..SampleLimit];
        Array.Sort(chosen);
        return chosen;
    }
}
