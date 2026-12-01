using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// The whole way with the real job server: the request is answered at once, Hangfire picks the job up in the same process, and the run
/// shows its progress through the API. Nothing here is replaced.
/// </summary>
[Collection(HangfireTestGroup.Name)]
public class SyncHangfireTests : IClassFixture<HangfireApiFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly HangfireApiFactory _factory;

    public SyncHangfireTests(HangfireApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task StartSync_IsAnsweredAtOnce_AndTheRunEndsInTheBackground()
    {
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL");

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
        var jobId = await _factory.QueryAsync(db => db.SyncRuns.Where(r => r.Id == runId).Select(r => r.HangfireJobId).SingleAsync(Ct));
        jobId.ShouldNotBeNullOrWhiteSpace();
        (await _factory.QueryAsync(db => db.Issues.CountAsync(issue => issue.ProjectId == world.ProjectId, Ct))).ShouldBe(Truth.Completed("SMALL").Count);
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

}
