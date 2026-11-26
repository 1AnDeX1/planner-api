using System.Net;
using Npgsql;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Hardening;

/// <summary>An application over a copy of a database, with a key ring of its own: what the stored credentials say to it is noise.</summary>
public sealed class KeylessApiFactory : SyncApiFactory
{
    public KeylessApiFactory(Func<string> database)
        : base(database)
    {
    }
}

/// <summary>
/// The Data Protection keys that encrypted the credentials of a tracker connection are gone (a volume lost, a restore from a dump without
/// the key ring). It was a 500; it is now an error with a code of its own, and the way out is the one the code points to: send the credentials again.
/// </summary>
public class LostKeysTests
{
    private const string Secret = "tracker-api-token-never-in-a-log-7731";

    [DockerFact]
    public async Task WhenTheKeysAreLost_NothingBreaksWith500_AndReplacingTheCredentialsMendsIt()
    {
        // The connection is made under the keys of the first application ...
        var original = new SyncApiFactory();
        SyncWorld world;
        Registered user;
        string databaseOfTheFirst;
        try
        {
            world = await SyncWorld.SetUpAsync(original, "SMALL", trackerToken: Secret);
            user = world.User;
            databaseOfTheFirst = original.DatabaseConnectionString;
        }
        finally
        {
            await original.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
        }

        // ... and read by a second one that has other keys.
        await using var keyless = new KeylessApiFactory(() => PostgresServer.CloneDatabase(databaseOfTheFirst));
        var client = keyless.CreateClient();
        var token = (await client.LoginAsync(user)).AccessToken;
        var mark = keyless.Logs.Mark();

        // The connection test says what is wrong, as a result (it is a question, not a failure of the request).
        var connectionUrl = $"/api/v1/connections/{world.ConnectionId}";
        using (var tested = await (await SyncWorld.SendAsync(client, HttpMethod.Post, $"{connectionUrl}/test", token)).ExpectAsync(HttpStatusCode.OK))
        {
            tested.RootElement.GetProperty("ok").GetBoolean().ShouldBeFalse();
            tested.RootElement.GetProperty("errorCode").GetString().ShouldBe("connection.credentials_unreadable");
        }

        // Anything that needs the tracker is a 409 with the code, not a 500.
        await (await SyncWorld.SendAsync(client, HttpMethod.Get, $"{connectionUrl}/projects", token))
            .AssertProblemAsync(HttpStatusCode.Conflict, "connection.credentials_unreadable");

        // An import is started, accepted, and fails with the same code in its record.
        var projectUrl = $"/api/v1/projects/{world.ProjectId}";
        (await (await SyncWorld.SendAsync(client, HttpMethod.Post, $"{projectUrl}/sync", token, new { kind = "full" })).ExpectAsync(HttpStatusCode.Accepted)).Dispose();
        using (var runs = await (await SyncWorld.SendAsync(client, HttpMethod.Get, $"{projectUrl}/sync-runs", token)).ExpectAsync(HttpStatusCode.OK))
        {
            var run = runs.RootElement.GetProperty("items")[0];
            run.GetProperty("status").GetString().ShouldBe("failed");
            run.GetProperty("errorCode").GetString().ShouldBe("connection.credentials_unreadable");
        }

        // The way out: send the credentials again. They are checked, encrypted with the keys that exist now, and everything works.
        (await (await SyncWorld.SendAsync(
                client,
                HttpMethod.Put,
                $"{connectionUrl}/credentials",
                token,
                new { credentials = new { email = "ann@example.com", token = Secret + "-new" } })).ExpectAsync(HttpStatusCode.OK)).Dispose();
        using (var tested = await (await SyncWorld.SendAsync(client, HttpMethod.Post, $"{connectionUrl}/test", token)).ExpectAsync(HttpStatusCode.OK))
        {
            tested.RootElement.GetProperty("ok").GetBoolean().ShouldBeTrue();
        }

        (await (await SyncWorld.SendAsync(client, HttpMethod.Get, $"{connectionUrl}/projects", token)).ExpectAsync(HttpStatusCode.OK)).Dispose();

        keyless.Logs.EventsSince(mark).ShouldNotContainSecrets(("the tracker token", Secret), ("the new tracker token", Secret + "-new"));
    }
}
