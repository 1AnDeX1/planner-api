using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Forecasting.Anthropic;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Queries;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests.Anthropic;

/// <summary>
/// The background extraction of concepts (plan 14, stage C) over a real database and a scripted service: it asks only for what is missing,
/// in batches, resumes after a failure, never throws when the service is down, and raises the index version when it saved something.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ExtractConceptsJobTests : IDisposable
{
    private const string Version = "concepts-test";

    private readonly PostgresFixture _postgres;

    public ExtractConceptsJobTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ScriptedExtractor : ITextConceptExtractor
    {
        private int _calls;

        public bool IsConfigured { get; set; } = true;

        public string Version { get; set; } = ExtractConceptsJobTests.Version;

        public int Calls => Volatile.Read(ref _calls);

        public List<int> BatchSizes { get; } = [];

        /// <summary>The answer to the call number <c>n</c> (from 1) for these tasks.</summary>
        public Func<int, IReadOnlyList<ConceptSource>, ConceptExtraction> Answer { get; set; } = (_, tasks) => Everything(tasks);

        public static ConceptExtraction Everything(IReadOnlyList<ConceptSource> tasks)
            => new(tasks.ToDictionary(task => task.Id, task => (IReadOnlyList<string>)["export", "topic " + task.Id]), null);

        public Task<ConceptExtraction> ExtractAsync(IReadOnlyList<ConceptSource> tasks, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref _calls);
            lock (BatchSizes)
            {
                BatchSizes.Add(tasks.Count);
            }

            return Task.FromResult(Answer(call, tasks));
        }
    }

    private sealed class RecordingWarmer : IForecastModelWarmer
    {
        public List<Guid> Requested { get; } = [];

        public void Request(Guid projectId) => Requested.Add(projectId);
    }

    private static async Task<IssueWorld> WorldAsync(PostgresFixture postgres, int issues, TextMode mode)
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await using var db = world.OpenContext();
        db.Issues.AddRange(Enumerable.Range(1, issues)
            .Select(i => world.NewIssue((10000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"SCRUM-{i}", $"Export report number {i}")));
        var project = await db.Projects.FindAsync([world.ProjectId], Ct);
        project!.ChangeForecastParameters(ForecastParameters.Default with { TextMode = mode }, TestData.Now);
        await db.SaveChangesAsync(Ct);
        return world;
    }

    private static async Task RunAsync(IssueWorld world, ScriptedExtractor extractor, int batchSize = 3, int concurrency = 1, RecordingWarmer? warmer = null)
    {
        await using var db = world.OpenContext();
        var job = new ExtractConceptsJob(
            new ConceptIndexStore(db),
            extractor,
            new ProjectQueries(db),
            warmer ?? new RecordingWarmer(),
            Backfill(db),
            new ProjectRepository(db),
            new UnitOfWork(db, NullLogger<UnitOfWork>.Instance),
            Options.Create(new AnthropicOptions { BatchSize = batchSize, MaxConcurrency = concurrency }),
            new FakeTimeProvider(TestData.Now),
            NullLogger<ExtractConceptsJob>.Instance);

        await job.RunAsync(world.ProjectId, Ct);
    }

    internal static FinalFeaturesBackfill Backfill(AppDbContext db)
        => new(new UnitOfWork(db, NullLogger<UnitOfWork>.Instance), new ImportQueries(db), new IssueRepository(db), new FakeTimeProvider(TestData.Now));

    private static Task<long> CountAsync(IssueWorld world, string where)
        => Sql.ScalarAsync<long>(world.ConnectionString, $"SELECT count(*) FROM planner.issue_features f JOIN planner.issue i ON i.id = f.issue_id WHERE i.project_id = @p AND {where}", ("p", world.ProjectId));

    private static Task<int> IndexVersionAsync(IssueWorld world)
        => Sql.ScalarAsync<int>(world.ConnectionString, "SELECT index_version FROM planner.project WHERE id = @p", ("p", world.ProjectId));

    [DockerFact]
    public async Task TheJob_ExtractsEveryMissingIssue_InBatches_AndStoresTheConceptsWithTheirVersion()
    {
        var world = await WorldAsync(_postgres, 8, TextMode.Claude);
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor, batchSize: 3);

        extractor.BatchSizes.ShouldBe([3, 3, 2]);
        (await CountAsync(world, $"f.concepts_version = '{Version}' AND f.concepts_built_at IS NOT NULL AND cardinality(f.concepts) = 2")).ShouldBe(8L);
        (await Sql.ColumnAsync(world.ConnectionString, "SELECT DISTINCT concepts[1] FROM planner.issue_features")).ShouldBe(["export"]);
    }

    private static Task<long> CountFinalAsync(IssueWorld world, string where)
        => Sql.ScalarAsync<long>(world.ConnectionString, $"SELECT count(*) FROM planner.issue_features_final f JOIN planner.issue i ON i.id = f.issue_id WHERE i.project_id = @p AND {where}", ("p", world.ProjectId));

    // The issues with these numbers are rewritten after the work: their final text differs from the text at creation.
    private static async Task RewriteAsync(IssueWorld world, params int[] numbers)
    {
        await using var db = world.OpenContext();
        foreach (var number in numbers)
        {
            var key = $"SCRUM-{number}";
            var issue = await db.Issues.SingleAsync(i => i.ProjectId == world.ProjectId && i.ExternalKey == key, Ct);
            var externalId = (10000 + number).ToString(System.Globalization.CultureInfo.InvariantCulture);
            issue.UpdateCurrentState(world.State(externalId, key, $"Rewritten report {number}"), EligibilitySettings.Default, TestData.Now);
        }

        await db.SaveChangesAsync(Ct);
    }

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task TheFinalFeatures_WithTheTextOfCreation_GetACopyOfTheConcepts_WithoutARequest()
    {
        var world = await WorldAsync(_postgres, 6, TextMode.Claude);
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor, batchSize: 3);

        extractor.BatchSizes.ShouldBe([3, 3], "only the snapshots at creation are sent");
        (await CountFinalAsync(world, $"f.concepts_version = '{Version}' AND f.concepts_built_at IS NOT NULL")).ShouldBe(6L);
        (await Sql.ScalarAsync<long>(
            world.ConnectionString,
            "SELECT count(*) FROM planner.issue_features_final f JOIN planner.issue_features c USING (issue_id) WHERE f.concepts = c.concepts")).ShouldBe(6L);
    }

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task TheFinalFeatures_WithAnotherText_AreSentToTheService_AndOnlyThose()
    {
        var world = await WorldAsync(_postgres, 6, TextMode.Claude);
        await RewriteAsync(world, 2, 5);
        var sent = new List<string>();
        var extractor = new ScriptedExtractor
        {
            Answer = (_, tasks) =>
            {
                lock (sent)
                {
                    sent.AddRange(tasks.Select(task => task.Title));
                }

                return ScriptedExtractor.Everything(tasks);
            },
        };

        await RunAsync(world, extractor, batchSize: 10);

        extractor.BatchSizes.ShouldBe([6, 2]);
        sent.Skip(6).ShouldBe(["Rewritten report 2", "Rewritten report 5"], ignoreOrder: true);
        (await CountFinalAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(6L);
        (await CountAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(6L);

        // A second run finds nothing to do: neither a request nor a copy, and the index version stays.
        var version = await IndexVersionAsync(world);
        await RunAsync(world, extractor, batchSize: 10);
        extractor.Calls.ShouldBe(2);
        (await IndexVersionAsync(world)).ShouldBe(version);
    }

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task TheJob_BuildsTheMissingFinalFeatures_BeforeTheirConcepts()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.issue_features_final");
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor, batchSize: 10);

        extractor.Calls.ShouldBe(1);
        (await CountFinalAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(4L);
    }

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task TheConceptsOfAFinalText_StayWhileTheTextDoes()
    {
        var world = await WorldAsync(_postgres, 3, TextMode.Claude);
        await RewriteAsync(world, 1);
        await RunAsync(world, new ScriptedExtractor(), batchSize: 10);

        // The same state imported again: the final features are rebuilt and keep their concepts.
        await RewriteAsync(world, 1);

        (await CountFinalAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(3L);
    }

    [DockerFact]
    public async Task TheJob_RaisesTheIndexVersionOnce_WhenItSavedSomething()
    {
        var world = await WorldAsync(_postgres, 8, TextMode.Claude);
        var before = await IndexVersionAsync(world);

        await RunAsync(world, new ScriptedExtractor(), batchSize: 3);

        (await IndexVersionAsync(world)).ShouldBe(before + 1, "the cached history and model are built again, with the concepts");
    }

    [DockerFact]
    public async Task TheJob_AsksForTheModelToBeBuilt_OnlyWhenItSavedSomething()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        var warmer = new RecordingWarmer();

        await RunAsync(world, new ScriptedExtractor(), warmer: warmer);
        warmer.Requested.ShouldBe([world.ProjectId], "the index version went up, so the model is built again in the background");

        var again = new RecordingWarmer();
        await RunAsync(world, new ScriptedExtractor(), warmer: again);
        again.Requested.ShouldBeEmpty("nothing was missing, nothing changed");
    }

    [DockerFact]
    public async Task TheJob_IsIdempotent_ASecondRunAsksForNothingAndChangesNothing()
    {
        var world = await WorldAsync(_postgres, 5, TextMode.Claude);
        var extractor = new ScriptedExtractor();
        await RunAsync(world, extractor);
        var calls = extractor.Calls;
        var version = await IndexVersionAsync(world);

        await RunAsync(world, extractor);

        extractor.Calls.ShouldBe(calls);
        (await IndexVersionAsync(world)).ShouldBe(version, "nothing was saved, so nothing is invalidated");
    }

    [DockerFact]
    public async Task TheJob_SkipsIssuesThatAlreadyHaveTheirConcepts()
    {
        var world = await WorldAsync(_postgres, 8, TextMode.Claude);
        await Sql.ExecuteAsync(
            world.ConnectionString,
            $"UPDATE planner.issue_features SET concepts = ARRAY['done'], concepts_version = '{Version}', concepts_built_at = now() WHERE issue_id IN (SELECT id FROM planner.issue ORDER BY external_key LIMIT 5)");
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor, batchSize: 10);

        extractor.BatchSizes.ShouldBe([3]);
        (await CountAsync(world, "f.concepts = ARRAY['done']")).ShouldBe(5L, "what was extracted is not asked again nor overwritten");
    }

    [DockerFact]
    public async Task TheJob_ConceptsOfAnotherVersion_AreExtractedAgain()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        await RunAsync(world, new ScriptedExtractor(), batchSize: 10);

        var next = new ScriptedExtractor { Version = "concepts-next" };
        await RunAsync(world, next, batchSize: 10);

        next.BatchSizes.ShouldBe([4]);
        (await CountAsync(world, "f.concepts_version = 'concepts-next'")).ShouldBe(4L);
    }

    [DockerFact]
    public async Task TheJob_AfterAPartialFailure_KeepsWhatWasSaved_AndTheNextRunTakesTheRest()
    {
        var world = await WorldAsync(_postgres, 8, TextMode.Claude);
        var extractor = new ScriptedExtractor { Answer = (call, tasks) => call == 2 ? ConceptExtraction.Failed(ConceptFailure.Unavailable) : ScriptedExtractor.Everything(tasks) };

        // One request at a time, so the second batch is the one that fails and the job stops there.
        await Should.NotThrowAsync(() => RunAsync(world, extractor, batchSize: 3, concurrency: 1));
        extractor.Calls.ShouldBe(2);
        (await CountAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(3L);

        extractor.Answer = (_, tasks) => ScriptedExtractor.Everything(tasks);
        await RunAsync(world, extractor, batchSize: 3, concurrency: 1);

        extractor.BatchSizes.ShouldBe([3, 3, 3, 2], "the second batch was asked again, then the third");
        (await CountAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(8L);
    }

    [DockerFact]
    public async Task TheJob_WhenTheServiceIsDown_DoesNotThrow_SavesNothing_AndLeavesTheVersionAlone()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        var before = await IndexVersionAsync(world);
        var extractor = new ScriptedExtractor { Answer = (_, _) => ConceptExtraction.Failed(ConceptFailure.Unavailable) };

        await Should.NotThrowAsync(() => RunAsync(world, extractor));

        (await CountAsync(world, "f.concepts_version IS NOT NULL")).ShouldBe(0L);
        (await IndexVersionAsync(world)).ShouldBe(before);
    }

    [DockerFact]
    public async Task TheJob_AnInvalidAnswer_IsAFailureToo_AndNothingIsSaved()
    {
        var world = await WorldAsync(_postgres, 3, TextMode.Claude);
        var extractor = new ScriptedExtractor { Answer = (_, _) => ConceptExtraction.Failed(ConceptFailure.InvalidResponse) };

        await Should.NotThrowAsync(() => RunAsync(world, extractor));

        (await CountAsync(world, "f.concepts_version IS NOT NULL")).ShouldBe(0L);
    }

    [DockerFact]
    public async Task TheJob_ATaskTheModelSkippedInAGoodAnswer_IsStoredAsHavingNone_AndNotAskedAgain()
    {
        var world = await WorldAsync(_postgres, 3, TextMode.Claude);
        var extractor = new ScriptedExtractor
        {
            // The answer has the first task only.
            Answer = (_, tasks) => new ConceptExtraction(new Dictionary<string, IReadOnlyList<string>> { [tasks[0].Id] = ["export"] }, null),
        };

        await RunAsync(world, extractor, batchSize: 10);
        await RunAsync(world, extractor, batchSize: 10);

        extractor.Calls.ShouldBe(1, "the two skipped tasks are not asked for again");
        (await CountAsync(world, "cardinality(f.concepts) = 0 AND f.concepts_version IS NOT NULL")).ShouldBe(2L);
        (await CountAsync(world, "cardinality(f.concepts) = 1")).ShouldBe(1L);
    }

    [DockerFact]
    public async Task TheJob_DoesNothing_WhenTheProjectComparesByWords()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Words);
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor);

        extractor.Calls.ShouldBe(0);
        (await CountAsync(world, "f.concepts_version IS NOT NULL")).ShouldBe(0L);
    }

    [DockerFact]
    public async Task TheJob_DoesNothing_WithoutAKey()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        var extractor = new ScriptedExtractor { IsConfigured = false };

        await RunAsync(world, extractor);

        extractor.Calls.ShouldBe(0);
    }

    [DockerFact]
    public async Task TheJob_ForAProjectThatIsGone_EndsQuietly()
    {
        var world = await WorldAsync(_postgres, 2, TextMode.Claude);
        var extractor = new ScriptedExtractor();

        await using var db = world.OpenContext();
        var job = new ExtractConceptsJob(
            new ConceptIndexStore(db), extractor, new ProjectQueries(db), new RecordingWarmer(), Backfill(db), new ProjectRepository(db), new UnitOfWork(db, NullLogger<UnitOfWork>.Instance),
            Options.Create(new AnthropicOptions()), new FakeTimeProvider(TestData.Now), NullLogger<ExtractConceptsJob>.Instance);

        await Should.NotThrowAsync(() => job.RunAsync(Guid.NewGuid(), Ct));
        extractor.Calls.ShouldBe(0);
    }

    [DockerFact]
    public async Task TheJob_WithSeveralRequestsAtOnce_StillExtractsEverythingOnce()
    {
        var world = await WorldAsync(_postgres, 9, TextMode.Claude);
        var extractor = new ScriptedExtractor();

        await RunAsync(world, extractor, batchSize: 2, concurrency: 3);

        extractor.BatchSizes.Sum().ShouldBe(9);
        (await CountAsync(world, $"f.concepts_version = '{Version}'")).ShouldBe(9L);
    }

    [DockerFact]
    public async Task TheJob_NeverSendsAnInternalIdToTheService_OnlyThePositionInTheBatch()
    {
        var world = await WorldAsync(_postgres, 4, TextMode.Claude);
        var sent = new List<string>();
        var extractor = new ScriptedExtractor
        {
            Answer = (_, tasks) =>
            {
                sent.AddRange(tasks.Select(task => task.Id));
                return ScriptedExtractor.Everything(tasks);
            },
        };

        await RunAsync(world, extractor, batchSize: 10);

        sent.ShouldBe(["1", "2", "3", "4"]);
    }
}
