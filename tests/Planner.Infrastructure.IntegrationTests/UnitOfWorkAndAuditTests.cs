using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class UnitOfWorkAndAuditTests
{
    private readonly PostgresFixture _postgres;

    public UnitOfWorkAndAuditTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static UnitOfWork NewUnitOfWork(AppDbContext db) => new(db, NullLogger<UnitOfWork>.Instance);

    private static AuditLog NewAuditLog(AppDbContext db, Guid? userId = null)
        => new(db, new FakeCurrentUser(userId), new FakeCorrelation("corr-1"), new FakeTimeProvider(TestData.Now));

    // ---- UnitOfWork

    [DockerFact]
    public async Task Execute_Success_SavesChanges()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                db.TrackerConnections.Add(Planner.Domain.Integrations.TrackerConnection.Create(
                    owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "https://demo.local", Planner.Domain.Integrations.AuthMode.None, "x", null, TestData.Now));
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(1);
    }

    [DockerFact]
    public async Task Execute_FailedResult_RollsBackAndDiscardsPendingChanges()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                db.TrackerConnections.Add(Planner.Domain.Integrations.TrackerConnection.Create(
                    owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "https://demo.local", Planner.Domain.Integrations.AuthMode.None, "x", null, TestData.Now));
                return Task.FromResult<Result<Unit>>(Error.Forbidden("x.denied"));
            },
            TestContext.Current.CancellationToken);

        result.Error!.Code.ShouldBe("x.denied");
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(0);
        db.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task Execute_Exception_RollsBackAndRethrows()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);

        await Should.ThrowAsync<InvalidOperationException>(() => NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                db.TrackerConnections.Add(Planner.Domain.Integrations.TrackerConnection.Create(
                    owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "https://demo.local", Planner.Domain.Integrations.AuthMode.None, "x", null, TestData.Now));
                throw new InvalidOperationException("boom");
            },
            TestContext.Current.CancellationToken));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(0);
        db.Database.CurrentTransaction.ShouldBeNull();
    }

    [DockerFact]
    public async Task OnCommitted_RunsAfterTheCommit_AndNotAfterARollback()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var unitOfWork = NewUnitOfWork(db);
        var calls = new List<string>();

        await unitOfWork.ExecuteAsync<Unit>(
            async ct =>
            {
                unitOfWork.OnCommitted(_ =>
                {
                    calls.Add("committed:" + (db.Database.CurrentTransaction is null ? "no-transaction" : "in-transaction"));
                    return Task.CompletedTask;
                });
                calls.Add("work");
                await Task.CompletedTask;
                return Unit.Value;
            },
            TestContext.Current.CancellationToken);

        await unitOfWork.ExecuteAsync<Unit>(
            _ =>
            {
                unitOfWork.OnCommitted(_ =>
                {
                    calls.Add("must-not-run");
                    return Task.CompletedTask;
                });
                return Task.FromResult<Result<Unit>>(Error.Conflict("x.failed"));
            },
            TestContext.Current.CancellationToken);

        calls.ShouldBe(["work", "committed:no-transaction"]);
    }

    [DockerFact]
    public async Task OnCommitted_FailingAction_DoesNotUndoTheCommitOrFailTheResult()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);
        var unitOfWork = NewUnitOfWork(db);
        var secondRan = false;

        var result = await unitOfWork.ExecuteAsync<Unit>(
            _ =>
            {
                db.TrackerConnections.Add(Planner.Domain.Integrations.TrackerConnection.Create(
                    owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "https://demo.local", Planner.Domain.Integrations.AuthMode.None, "x", null, TestData.Now));
                unitOfWork.OnCommitted(_ => throw new InvalidOperationException("job queue is down"));
                unitOfWork.OnCommitted(_ =>
                {
                    secondRan = true;
                    return Task.CompletedTask;
                });
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        secondRan.ShouldBeTrue();
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(1);
    }

    [DockerFact]
    public async Task Execute_Nested_JoinsTheRunningTransaction()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);
        var unitOfWork = NewUnitOfWork(db);
        Result<Unit>? inner = null;

        var outer = await unitOfWork.ExecuteAsync<Unit>(
            async ct =>
            {
                inner = await unitOfWork.ExecuteAsync<Unit>(
                    _ =>
                    {
                        db.TrackerConnections.Add(Planner.Domain.Integrations.TrackerConnection.Create(
                            owner, Planner.Domain.Integrations.TrackerType.Fake, "Demo", "https://demo.local", Planner.Domain.Integrations.AuthMode.None, "x", null, TestData.Now));
                        return Task.FromResult<Result<Unit>>(Unit.Value);
                    },
                    ct);

                // Nothing is committed by the inner call: the outer one decides.
                (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(0);
                return Error.Conflict("x.outer_fails");
            },
            TestContext.Current.CancellationToken);

        inner!.IsSuccess.ShouldBeTrue();
        outer.Error!.Code.ShouldBe("x.outer_fails");
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(0);
    }

    [DockerFact]
    public async Task Execute_ConcurrentChangeOfTheSameAggregate_ReturnsAConflict()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid projectId;
        await using (var setup = PostgresFixture.CreateContext(connectionString))
        {
            projectId = (await TestData.AddProjectAsync(setup)).Project.Id;
        }

        await using var first = PostgresFixture.CreateContext(connectionString);
        await using var second = PostgresFixture.CreateContext(connectionString);
        var projectInFirst = (await new ProjectRepository(first).GetAsync(projectId, TestContext.Current.CancellationToken))!;
        var projectInSecond = (await new ProjectRepository(second).GetAsync(projectId, TestContext.Current.CancellationToken))!;

        projectInFirst.ChangeForecastParameters(ForecastParameters.Default with { NCl = 11 }, TestData.Now.AddMinutes(1));
        (await NewUnitOfWork(first).ExecuteAsync<Unit>(_ => Task.FromResult<Result<Unit>>(Unit.Value), TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();

        projectInSecond.ChangeForecastParameters(ForecastParameters.Default with { NCl = 12 }, TestData.Now.AddMinutes(2));
        var result = await NewUnitOfWork(second).ExecuteAsync<Unit>(_ => Task.FromResult<Result<Unit>>(Unit.Value), TestContext.Current.CancellationToken);

        result.Error!.Code.ShouldBe("common.concurrency_conflict");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        await using var check = PostgresFixture.CreateContext(connectionString);
        (await new ProjectRepository(check).GetAsync(projectId, TestContext.Current.CancellationToken))!.ForecastParameters.NCl.ShouldBe(11);
    }

    [DockerFact]
    public async Task Concurrency_ConnectionToken_Also_Detects_ConflictingUpdates()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid connectionId;
        await using (var setup = PostgresFixture.CreateContext(connectionString))
        {
            var owner = await TestData.AddUserAsync(setup);
            connectionId = (await TestData.AddConnectionAsync(setup, owner)).Id;
        }

        await using var first = PostgresFixture.CreateContext(connectionString);
        await using var second = PostgresFixture.CreateContext(connectionString);
        var inFirst = (await new TrackerConnectionRepository(first).GetAsync(connectionId, TestContext.Current.CancellationToken))!;
        var inSecond = (await new TrackerConnectionRepository(second).GetAsync(connectionId, TestContext.Current.CancellationToken))!;

        inFirst.MarkInvalid(TestData.Now.AddMinutes(1));
        await first.SaveChangesAsync(TestContext.Current.CancellationToken);
        inSecond.Revoke(TestData.Now.AddMinutes(2));

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    // ---- audit_log

    [DockerFact]
    public async Task AuditLog_Insert_StoresEntryWithUserTimeAndCorrelation()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var userId = Guid.NewGuid();
        var projectId = Guid.NewGuid();

        NewAuditLog(db, userId).Record(new AuditRecord(
            AuditActions.ParametersChanged,
            projectId,
            "project",
            projectId.ToString(),
            new Dictionary<string, object?> { ["before"] = new Dictionary<string, object?> { ["k"] = 10 }, ["after"] = new Dictionary<string, object?> { ["k"] = 12 } }));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await using var check = PostgresFixture.CreateContext(connectionString);
        var entry = await check.AuditLog.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        entry.Id.ShouldBeGreaterThan(0);
        entry.At.ShouldBe(TestData.Now);
        entry.UserId.ShouldBe(userId);
        entry.ProjectId.ShouldBe(projectId);
        entry.Action.ShouldBe("parameters.changed");
        entry.CorrelationId.ShouldBe("corr-1");
        entry.Details.ShouldNotBeNull();
        (await Sql.ScalarAsync<string>(connectionString, "SELECT details::text FROM planner.audit_log"))!.ShouldContain("\"after\"");
    }

    [DockerFact]
    public async Task AuditLog_RejectsUpdate()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await InsertOneAuditRowAsync(connectionString);

        var ex = await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(connectionString, "UPDATE planner.audit_log SET action = 'project.deleted'"));

        ex.MessageText.ShouldContain("audit_log is append-only");
    }

    [DockerFact]
    public async Task AuditLog_RejectsDelete()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await InsertOneAuditRowAsync(connectionString);

        var ex = await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(connectionString, "DELETE FROM planner.audit_log"));

        ex.MessageText.ShouldContain("audit_log is append-only");
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.audit_log")).ShouldBe(1);
    }

    [DockerFact]
    public async Task AuditLog_RejectsTruncate()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await InsertOneAuditRowAsync(connectionString);

        await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(connectionString, "TRUNCATE planner.audit_log"));
    }

    [DockerFact]
    public async Task AuditLog_IdIsGeneratedAlways_SoItCannotBeSupplied()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(
            connectionString,
            "INSERT INTO planner.audit_log (id, at, action, target_type) VALUES (5, now(), 'project.created', 'project')"));
    }

    [DockerFact]
    public async Task AuditLog_IsAtomicWithTheUnitOfWork()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var unitOfWork = NewUnitOfWork(db);
        var audit = NewAuditLog(db);

        await unitOfWork.ExecuteAsync<Unit>(
            _ =>
            {
                audit.Record(new AuditRecord(AuditActions.ProjectCreated, null, "project"));
                return Task.FromResult<Result<Unit>>(Error.Conflict("x.rolled_back"));
            },
            TestContext.Current.CancellationToken);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.audit_log")).ShouldBe(0);

        await unitOfWork.ExecuteAsync<Unit>(
            _ =>
            {
                audit.Record(new AuditRecord(AuditActions.ProjectCreated, null, "project"));
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            TestContext.Current.CancellationToken);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.audit_log")).ShouldBe(1);
    }

    [DockerFact]
    public async Task AuditLog_ForbiddenDetailKey_IsRejectedBeforeAnythingIsSaved()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        Should.Throw<Planner.Domain.Common.DomainException>(() => NewAuditLog(db).Record(
            new AuditRecord(AuditActions.ProjectCreated, null, "project", Details: new Dictionary<string, object?> { ["password"] = "x" })));

        db.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    private static async Task InsertOneAuditRowAsync(string connectionString)
    {
        await using var db = PostgresFixture.CreateContext(connectionString);
        NewAuditLog(db).Record(new AuditRecord(AuditActions.ProjectCreated, null, "project"));
        await db.SaveChangesAsync();
    }
}
