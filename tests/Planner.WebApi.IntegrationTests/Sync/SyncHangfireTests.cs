using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// The whole way with the real job server: the request is answered at once, Hangfire picks the job up in the same process, and the run
/// shows its progress through the API. Nothing here is replaced.
/// </summary>
public class SyncHangfireTests(HangfireApiFactory factory) : IClassFixture<HangfireApiFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task StartSync_IsAnsweredAtOnce_AndTheRunEndsInTheBackground()
    {
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");

        var response = await world.StartSyncAsync("full");

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using var accepted = await response.ReadJsonAsync();
        var runId = accepted.RootElement.GetProperty("syncRunId").GetGuid();

        (await WaitForEndAsync(world, runId)).ShouldBe("succeeded");

        using var runs = await world.GetJsonAsync("/sync-runs");
        var run = runs.RootElement.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == runId);
        run.GetProperty("kind").GetString().ShouldBe("full");
        run.GetProperty("fetchedCount").GetInt32().ShouldBe(Truth.Completed("SMALL").Count);
        run.GetProperty("upsertedCount").GetInt32().ShouldBe(Truth.Completed("SMALL").Count);
        run.GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("SMALL").Count);
        run.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);

        // The id of the Hangfire job was remembered, and the data is in.
        var jobId = await factory.QueryAsync(db => db.SyncRuns.Where(r => r.Id == runId).Select(r => r.HangfireJobId).SingleAsync(Ct));
        jobId.ShouldNotBeNullOrWhiteSpace();
        (await factory.QueryAsync(db => db.Issues.CountAsync(issue => issue.ProjectId == world.ProjectId, Ct))).ShouldBe(Truth.Completed("SMALL").Count);
    }

    [DockerFact]
    public async Task ARecomputationAskedForByAChangeOfRoles_IsAlsoDoneByTheJobServer()
    {
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");
        (await WaitForEndAsync(world, await world.StartSyncAcceptedAsync("full"))).ShouldBe("succeeded");

        using var statuses = await world.GetJsonAsync("/statuses");
        var codeReview = statuses.RootElement.EnumerateArray().Single(status => status.GetProperty("name").GetString() == "Code Review").GetProperty("id").GetGuid();
        var response = await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = new[] { new { statusId = codeReview, role = "inWork" } } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var recomputeId = await WaitForRunAsync(world, kind: "recompute");
        (await WaitForEndAsync(world, recomputeId)).ShouldBe("succeeded");
    }

    private static async Task<string> WaitForEndAsync(SyncWorld world, Guid runId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Timeout);

        while (true)
        {
            using var runs = await world.GetJsonAsync("/sync-runs");
            var status = runs.RootElement.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("id").GetGuid() == runId)
                .Select(item => item.GetProperty("status").GetString()!)
                .FirstOrDefault("missing");
            if (status is "succeeded" or "failed" or "cancelled")
            {
                return status;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), timeout.Token);
        }
    }

    private static async Task<Guid> WaitForRunAsync(SyncWorld world, string kind)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Timeout);

        while (true)
        {
            using var runs = await world.GetJsonAsync("/sync-runs");
            foreach (var item in runs.RootElement.GetProperty("items").EnumerateArray())
            {
                if (item.GetProperty("kind").GetString() == kind)
                {
                    return item.GetProperty("id").GetGuid();
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), timeout.Token);
        }
    }
}
