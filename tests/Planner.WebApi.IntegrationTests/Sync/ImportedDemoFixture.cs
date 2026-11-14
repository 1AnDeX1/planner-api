using System.Net;
using System.Text.Json;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// One application with DEMO and SMALL already imported (the team lead has confirmed the roles of the workflow, as the demo seed does),
/// for the tests that only read. The log events of the import are kept for the checks of what must never be logged.
/// </summary>
public sealed class ImportedDemoFixture : IAsyncLifetime
{
    public const string TrackerToken = "tok-SECRET-5d1b7e90-do-not-log";

    internal SyncApiFactory Factory { get; } = new();

    internal SyncWorld Demo { get; private set; } = null!;

    internal SyncWorld Small { get; private set; } = null!;

    internal IReadOnlyList<CapturedLogEvent> ImportLogs { get; private set; } = [];

    public async ValueTask InitializeAsync()
    {
        var mark = Factory.Logs.Mark();

        Demo = await SyncWorld.SetUpAsync(Factory, "DEMO", trackerToken: TrackerToken);
        Small = await SyncWorld.SetUpAsync(Factory, "SMALL");

        foreach (var world in new[] { Demo, Small })
        {
            await ConfirmWorkflowRolesAsync(world);
            await world.StartSyncAcceptedAsync("full");
        }

        ImportLogs = Factory.Logs.EventsSince(mark);
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();

    // What the demo seed does: the roles the system suggested for the statuses of the workflow are confirmed as they are.
    private static async Task ConfirmWorkflowRolesAsync(SyncWorld world)
    {
        using var statuses = await world.GetJsonAsync("/statuses");
        var confirmations = statuses.RootElement.EnumerateArray()
            .Where(status => status.GetProperty("inWorkflow").GetBoolean())
            .Select(status => new { statusId = status.GetProperty("id").GetGuid(), role = status.GetProperty("suggestedRole").GetString() })
            .ToArray();

        var response = await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = confirmations });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    internal static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    internal static string CamelCase(Enum value) => CamelCase(value.ToString());
}
