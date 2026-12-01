using System.Net;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>Plan 09, test 12: disconnecting a project deletes everything stored for it, and nothing else.</summary>
[Collection(AdminTestGroup.Name)]
[Trait("UC", "UC-09")]
public class DeleteProjectApiTests
{
    private readonly AdminFixture _fixture;

    public DeleteProjectApiTests(AdminFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task DeleteProject_RemovesEveryRowOfTheProject_AndNothingOfAnyoneElse()
    {
        var factory = _fixture.Factory;
        var world = await AdminSupport.ImportedAsync(factory, "SMALL");
        var untouched = await AdminSupport.ImportedAsync(factory, "SMALL");
        var dev = await AdminSupport.AddMemberAsync(world, "developer");

        // A forecast with analogs (the history of SMALL is too thin: the nearest issues are stored) and a few runs.
        (await AdminSupport.CreateForecastAsync(world, dev.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nCl = 12 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var before = await AdminSupport.RowCountsAsync(factory, world.ProjectId);
        var untouchedBefore = await AdminSupport.RowCountsAsync(factory, untouched.ProjectId);
        foreach (var (table, count) in before)
        {
            count.ShouldBeGreaterThan(0, $"the scenario must put rows in {table}, otherwise the check below proves nothing");
        }

        var peopleBefore = await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().CountAsync(person => person.ConnectionId == world.ConnectionId, Ct));
        peopleBefore.ShouldBeGreaterThan(0);

        // Refused: a wrong key, a developer, a queued import, and (until the project is gone) a connection that is still in use.
        await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "DEMO" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "confirmKey", "mismatch");
        await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "confirmKey", "required");
        await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "SMALL" }, dev.AccessToken))
            .AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        await (await SyncWorld.SendAsync(world.Client, HttpMethod.Delete, $"/api/v1/connections/{world.ConnectionId}", world.Token))
            .AssertProblemAsync(HttpStatusCode.Conflict, "connection.in_use");

        factory.Scheduler.Manual = true;
        try
        {
            (await world.StartSyncAsync("full")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "SMALL" }))
                .AssertProblemAsync(HttpStatusCode.Conflict, "sync.already_running");
            (await AdminSupport.RowCountsAsync(factory, world.ProjectId)).Where(pair => pair.Key != "sync_run").ShouldBe(before.Where(pair => pair.Key != "sync_run"));
        }
        finally
        {
            factory.Scheduler.Manual = false;
            await factory.Scheduler.RunPendingAsync();
        }

        var issuesBefore = (await AdminSupport.RowCountsAsync(factory, world.ProjectId))["issue"];
        var journalBefore = await factory.QueryAsync(db => db.AuditLog.AsNoTracking().CountAsync(e => e.ProjectId == world.ProjectId, Ct));

        // The key is compared without regard to case.
        (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "small" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Not one row of the project is left in any table that refers to it; another project is exactly as it was.
        (await AdminSupport.RowCountsAsync(factory, world.ProjectId)).ShouldAllBe(pair => pair.Value == 0);
        (await AdminSupport.RowCountsAsync(factory, untouched.ProjectId)).ShouldBe(untouchedBefore);

        // The people of the tracker and the connection stay, and the connection can now be deleted.
        (await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().CountAsync(person => person.ConnectionId == world.ConnectionId, Ct))).ShouldBe(peopleBefore);
        using (var connections = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/connections", world.Token)).ExpectAsync(HttpStatusCode.OK))
        {
            connections.RootElement.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ShouldContain(world.ConnectionId);
        }

        // The journal keeps the project's history and ends with the deletion (written in the same transaction).
        var entries = await factory.QueryAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ProjectId == world.ProjectId).OrderBy(e => e.Id).ToListAsync(Ct));
        entries.Count.ShouldBe(journalBefore + 1);
        var deleted = entries.Last();
        deleted.Action.ShouldBe(AuditActions.ProjectDeleted);
        deleted.TargetType.ShouldBe("project");
        deleted.UserId.ShouldBe(world.User.UserId);
        deleted.Details!["externalKey"]!.ToString().ShouldBe("SMALL");
        deleted.Details["issueCount"]!.ToString().ShouldBe(issuesBefore.ToString(System.Globalization.CultureInfo.InvariantCulture));
        entries.Select(e => e.Action).ShouldContain(AuditActions.ProjectCreated);

        // Gone for everyone: nobody is a member any more, and a second delete finds nothing.
        await (await world.SendAsync(HttpMethod.Get, string.Empty)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await world.SendAsync(HttpMethod.Get, string.Empty, null, dev.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "SMALL" })).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        using (var me = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/me", dev.AccessToken)).ExpectAsync(HttpStatusCode.OK))
        {
            me.RootElement.GetProperty("memberships").GetArrayLength().ShouldBe(0);
        }

        (await SyncWorld.SendAsync(world.Client, HttpMethod.Delete, $"/api/v1/connections/{world.ConnectionId}", world.Token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await factory.QueryAsync(db => db.TrackerPeople.AsNoTracking().CountAsync(person => person.ConnectionId == world.ConnectionId, Ct))).ShouldBe(0, "people go with their connection");
    }

    [DockerFact]
    public async Task DeleteProject_AStrangerCannotDelete_AndTheProjectStays()
    {
        var factory = _fixture.Factory;
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");
        var stranger = await world.Client.RegisterAsync();

        await (await world.SendAsync(HttpMethod.Delete, string.Empty, new { confirmKey = "SMALL" }, stranger.AccessToken))
            .AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");

        (await AdminSupport.RowCountsAsync(factory, world.ProjectId))["project"].ShouldBe(1);
    }
}
