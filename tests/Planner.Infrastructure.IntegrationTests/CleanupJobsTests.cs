using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Planner.Application.Features.Sync;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Counts the DELETE statements a context sends: the proof that a job works in batches.</summary>
internal sealed class DeleteCounter : DbCommandInterceptor
{
    private int _deletes;

    public int Deletes => Volatile.Read(ref _deletes);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Increment(ref _deletes);
        }

        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
}

/// <summary>The recurring cleanup jobs of plan 11 (<c>RefreshTokenCleanupJob</c>, <c>SyncRunRetentionJob</c>) against a real database.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class CleanupJobsTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public CleanupJobsTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static AppDbContext Context(string connectionString, DeleteCounter? counter = null)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>().Configure(connectionString);
        if (counter is not null)
        {
            builder.AddInterceptors(counter);
        }

        return new AppDbContext(builder.Options);
    }

    private static RefreshTokenCleanupJob TokenJob(AppDbContext db, FakeTimeProvider time, int retentionDays = 7)
        => new(db, Options.Create(new CleanupOptions { RefreshTokenRetentionDays = retentionDays }), time, NullLogger<RefreshTokenCleanupJob>.Instance);

    private static SyncRunRetentionJob RunJob(AppDbContext db, FakeTimeProvider time, int retentionDays = 180)
        => new(db, Options.Create(new SyncOptions { RunRetentionDays = retentionDays }), time, NullLogger<SyncRunRetentionJob>.Instance);

    private static RefreshToken Token(Guid userId, DateTimeOffset now, TimeSpan expiresIn, TimeSpan? revokedAgo = null, Guid? replacedBy = null)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAt = now - TimeSpan.FromDays(30),
            ExpiresAt = now + expiresIn,
            RevokedAt = revokedAgo is null ? null : now - revokedAgo,
            ReplacedById = replacedBy,
        };

    // ---- refresh tokens ----

    [DockerFact]
    public async Task RefreshTokens_OnlyExpiredAndRevokedOlderThanTheThresholdAreRemoved()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(TestData.Now);
        var now = time.GetUtcNow();
        await using var db = Context(connectionString);
        var user = await TestData.AddUserAsync(db);

        var expiredLongAgo = Token(user, now, -TimeSpan.FromDays(8));
        var expiredRecently = Token(user, now, -TimeSpan.FromDays(6));
        var revokedLongAgo = Token(user, now, TimeSpan.FromDays(5), revokedAgo: TimeSpan.FromDays(8));
        var revokedRecently = Token(user, now, TimeSpan.FromDays(5), revokedAgo: TimeSpan.FromDays(6));
        var active = Token(user, now, TimeSpan.FromDays(10));

        // The chain of a rotation that happened seconds ago: the old token (revoked, pointing to the new one) is what reuse detection looks at.
        var rotatedNow = Token(user, now, TimeSpan.FromDays(14));
        var rotatedFrom = Token(user, now, TimeSpan.FromDays(13), revokedAgo: TimeSpan.FromSeconds(3), replacedBy: rotatedNow.Id);

        // An old chain whose newest link is still in use: the old link goes, the newest stays.
        var inUse = Token(user, now, TimeSpan.FromDays(14));
        var oldLink = Token(user, now, TimeSpan.FromDays(1), revokedAgo: TimeSpan.FromDays(9), replacedBy: inUse.Id);

        // An old chain that is gone altogether: removed from its oldest end, whatever the order of the rows.
        var chainEnd = Token(user, now, -TimeSpan.FromDays(20), revokedAgo: TimeSpan.FromDays(25));
        var chainMiddle = Token(user, now, -TimeSpan.FromDays(25), revokedAgo: TimeSpan.FromDays(30), replacedBy: chainEnd.Id);
        var chainStart = Token(user, now, -TimeSpan.FromDays(30), revokedAgo: TimeSpan.FromDays(35), replacedBy: chainMiddle.Id);

        // The new end of a chain is saved first: the database accepts the pointer only to a row that exists.
        db.RefreshTokens.AddRange(expiredLongAgo, expiredRecently, revokedLongAgo, revokedRecently, active, rotatedNow, inUse, chainEnd);
        await db.SaveChangesAsync(Ct);
        db.RefreshTokens.AddRange(rotatedFrom, oldLink, chainMiddle);
        await db.SaveChangesAsync(Ct);
        db.RefreshTokens.Add(chainStart);
        await db.SaveChangesAsync(Ct);

        var removed = await TokenJob(db, time).CleanAsync(Ct);

        var remaining = await db.RefreshTokens.AsNoTracking().Select(token => token.Id).ToListAsync(Ct);
        remaining.Order().ShouldBe(
            new[] { expiredRecently, revokedRecently, active, rotatedNow, rotatedFrom, inUse }.Select(token => token.Id).Order(),
            "only what is older than seven days after it ended goes, and what a living token still points to is not cut off");
        removed.ShouldBe(6);
    }

    [DockerFact]
    public async Task RefreshTokens_CleanupIsIdempotent_AndRespectsTheConfiguredRetention()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(TestData.Now);
        var now = time.GetUtcNow();
        await using var db = Context(connectionString);
        var user = await TestData.AddUserAsync(db);
        db.RefreshTokens.AddRange(Token(user, now, -TimeSpan.FromDays(8)), Token(user, now, -TimeSpan.FromDays(2)), Token(user, now, TimeSpan.FromDays(3)));
        await db.SaveChangesAsync(Ct);

        (await TokenJob(db, time, retentionDays: 1).CleanAsync(Ct)).ShouldBe(2, "with a retention of one day both expired tokens are old enough");
        (await TokenJob(db, time, retentionDays: 1).CleanAsync(Ct)).ShouldBe(0, "a second run finds nothing to do");
        (await db.RefreshTokens.CountAsync(Ct)).ShouldBe(1);
    }

    [DockerFact]
    public async Task RefreshTokens_3500Rows_AreRemovedInBatches()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(TestData.Now);
        var now = time.GetUtcNow();
        await using (var seed = Context(connectionString))
        {
            var user = await TestData.AddUserAsync(seed);
            seed.RefreshTokens.AddRange(Enumerable.Range(0, 3500).Select(_ => Token(user, now, -TimeSpan.FromDays(10))));
            seed.RefreshTokens.Add(Token(user, now, TimeSpan.FromDays(10)));
            await seed.SaveChangesAsync(Ct);
        }

        var counter = new DeleteCounter();
        await using var db = Context(connectionString, counter);

        var removed = await TokenJob(db, time).CleanAsync(Ct);

        removed.ShouldBe(3500);
        counter.Deletes.ShouldBeGreaterThanOrEqualTo(4, "3500 rows are 1000 + 1000 + 1000 + 500, then one empty round to know it is done");
        (await db.RefreshTokens.CountAsync(Ct)).ShouldBe(1);
    }

    // ---- sync runs ----

    private static Task<int> InsertRunsAsync(string connectionString, Guid projectId, string status, int count, int firstAgeDays, DateTimeOffset now)
        => Sql.ExecuteAsync(
            connectionString,
            """
            INSERT INTO planner.sync_run (id, project_id, kind, status, created_at, started_at, finished_at)
            SELECT gen_random_uuid(), @project, 'full', @status,
                   @now - (interval '1 day' * @first) - (interval '1 minute' * g),
                   @now - (interval '1 day' * @first) - (interval '1 minute' * g),
                   @now - (interval '1 day' * @first) - (interval '1 minute' * g)
            FROM generate_series(1, @count) AS g
            """,
            ("project", projectId),
            ("status", status),
            ("now", now),
            ("first", firstAgeDays),
            ("count", count));

    private static async Task<Guid> AddProjectAsync(string connectionString, string key)
    {
        await using var db = Context(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db, key, key);
        return project.Id;
    }

    private static async Task<int> CountRunsAsync(string connectionString, Guid projectId)
        => (int)await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run WHERE project_id = @p", ("p", projectId));

    [DockerFact]
    public async Task SyncRuns_TheNewest20AndEveryActiveRunStay_OldFinishedOnesGo()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(TestData.Now);
        var now = time.GetUtcNow();

        // A: 30 finished runs, all older than the retention, and an active run older still (it is the 31st by age).
        var busy = await AddProjectAsync(connectionString, "BUSY");
        await InsertRunsAsync(connectionString, busy, "succeeded", 15, firstAgeDays: 200, now);
        await InsertRunsAsync(connectionString, busy, "failed", 10, firstAgeDays: 220, now);
        await InsertRunsAsync(connectionString, busy, "cancelled", 5, firstAgeDays: 240, now);
        await Sql.ExecuteAsync(
            connectionString,
            "INSERT INTO planner.sync_run (id, project_id, kind, status, created_at, started_at) VALUES (gen_random_uuid(), @p, 'incremental', 'running', @at, @at)",
            ("p", busy),
            ("at", now - TimeSpan.FromDays(300)));

        // B: 25 finished runs, all younger than the retention: nothing goes whatever their number.
        var recent = await AddProjectAsync(connectionString, "RECENT");
        await InsertRunsAsync(connectionString, recent, "succeeded", 25, firstAgeDays: 10, now);

        // C: 5 old finished runs: fewer than 20, so all stay.
        var quiet = await AddProjectAsync(connectionString, "QUIET");
        await InsertRunsAsync(connectionString, quiet, "succeeded", 5, firstAgeDays: 400, now);

        await using var db = Context(connectionString);
        var removed = await RunJob(db, time).CleanAsync(Ct);

        removed.ShouldBe(10, "A had 30 old finished runs and keeps its 20 newest; the active run is not one of them");
        (await CountRunsAsync(connectionString, busy)).ShouldBe(21, "20 finished runs and the active one");
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run WHERE project_id = @p AND status = 'running'", ("p", busy))).ShouldBe(1);
        (await CountRunsAsync(connectionString, recent)).ShouldBe(25);
        (await CountRunsAsync(connectionString, quiet)).ShouldBe(5);

        // What stays of A is the newest part: the 15 succeeded runs and 5 of the 10 failed ones.
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run WHERE project_id = @p AND status = 'succeeded'", ("p", busy))).ShouldBe(15);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run WHERE project_id = @p AND status = 'failed'", ("p", busy))).ShouldBe(5);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run WHERE project_id = @p AND status = 'cancelled'", ("p", busy))).ShouldBe(0);

        (await RunJob(db, time).CleanAsync(Ct)).ShouldBe(0, "a second run finds nothing to do");
    }

    [DockerFact]
    public async Task SyncRuns_3520OldRuns_AreRemovedInBatches_Leaving20()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(TestData.Now);
        var now = time.GetUtcNow();
        var project = await AddProjectAsync(connectionString, "MANY");
        await InsertRunsAsync(connectionString, project, "succeeded", 3520, firstAgeDays: 200, now);

        var counter = new DeleteCounter();
        await using var db = Context(connectionString, counter);

        var removed = await RunJob(db, time).CleanAsync(Ct);

        removed.ShouldBe(3500);
        counter.Deletes.ShouldBeGreaterThanOrEqualTo(4);
        (await CountRunsAsync(connectionString, project)).ShouldBe(20);
    }
}
