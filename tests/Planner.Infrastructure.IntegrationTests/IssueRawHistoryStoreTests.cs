using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class IssueRawHistoryStoreTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Fetched = new(2026, 3, 5, 8, 30, 0, TimeSpan.Zero);

    private static string Payload(Guid author)
        => RawHistorySerializer.Serialize(
        [
            new RawChange(IssueWorld.At(2, 10), "status", "status", "1", "To Do", "2", "In Progress", author),
            new RawChange(IssueWorld.At(3, 15), "status", "status", "2", "In Progress", "4", "Done", null),
        ]);

    [DockerFact]
    public async Task Get_WithoutHistory_ReturnsNull()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();

        (await new IssueRawHistoryStore(db).GetAsync(issue.Id, Ct)).ShouldBeNull();
    }

    [DockerFact]
    public async Task Upsert_StoresThePayloadAsJsonb_AndReadsItBack()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();
        var payload = Payload(world.Alice);

        await using (var db = world.OpenContext())
        {
            await new IssueRawHistoryStore(db).UpsertAsync(issue.Id, payload, "fake-1", Fetched, Ct);
        }

        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT pg_typeof(payload)::text FROM planner.issue_raw_history")).ShouldBe("jsonb");

        await using var read = world.OpenContext();
        var history = await new IssueRawHistoryStore(read).GetAsync(issue.Id, Ct);

        history.ShouldNotBeNull();
        history.SourceVersion.ShouldBe("fake-1");
        history.FetchedAt.ShouldBe(Fetched);
        using var original = JsonDocument.Parse(payload);
        using var stored = JsonDocument.Parse(history.PayloadJson);
        stored.RootElement.GetArrayLength().ShouldBe(2);
        stored.RootElement[0].GetProperty("authorPersonId").GetGuid().ShouldBe(world.Alice);
        stored.RootElement[0].GetProperty("to").GetString().ShouldBe("In Progress");
        stored.RootElement[1].GetProperty("authorPersonId").ValueKind.ShouldBe(JsonValueKind.Null);
        stored.RootElement[0].GetProperty("at").GetDateTimeOffset().ShouldBe(original.RootElement[0].GetProperty("at").GetDateTimeOffset());
    }

    [DockerFact]
    public async Task Upsert_Twice_LeavesOneRowWithTheLatestValues()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var store = new IssueRawHistoryStore(db);
            await store.UpsertAsync(issue.Id, Payload(world.Alice), "fake-1", Fetched, Ct);
            await store.UpsertAsync(issue.Id, "[]", "fake-2", Fetched.AddHours(3), Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_raw_history")).ShouldBe(1);

        await using var read = world.OpenContext();
        var history = await new IssueRawHistoryStore(read).GetAsync(issue.Id, Ct);
        history!.SourceVersion.ShouldBe("fake-2");
        history.FetchedAt.ShouldBe(Fetched.AddHours(3));
        history.PayloadJson.ShouldBe("[]");
    }

    [DockerFact]
    public async Task Upsert_OfAnUnknownIssue_Fails()
    {
        var world = await IssueWorld.CreateAsync(postgres);

        await using var db = world.OpenContext();

        await Should.ThrowAsync<Exception>(() => new IssueRawHistoryStore(db).UpsertAsync(Guid.NewGuid(), "[]", "fake-1", Fetched, Ct));
    }

    [DockerFact]
    public async Task Upsert_InsideATransaction_IsRolledBackWithIt()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await new IssueRawHistoryStore(db).UpsertAsync(issue.Id, "[]", "fake-1", Fetched, Ct);
            await transaction.RollbackAsync(Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_raw_history")).ShouldBe(0);
    }

    [DockerFact]
    public async Task Upsert_ConvertsAnOffsetTimeToUtc()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        await new IssueRawHistoryStore(db).UpsertAsync(issue.Id, "[]", "fake-1", Fetched.ToOffset(TimeSpan.FromHours(2)), Ct);

        var history = await new IssueRawHistoryStore(db).GetAsync(issue.Id, Ct);
        history!.FetchedAt.ShouldBe(Fetched);
        history.FetchedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [DockerFact]
    public async Task Payload_IsNotTrackedByTheContext()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var issue = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        var store = new IssueRawHistoryStore(db);
        await store.UpsertAsync(issue.Id, "[]", "fake-1", Fetched, Ct);
        await store.GetAsync(issue.Id, Ct);

        db.ChangeTracker.Entries().ShouldBeEmpty();
    }
}
