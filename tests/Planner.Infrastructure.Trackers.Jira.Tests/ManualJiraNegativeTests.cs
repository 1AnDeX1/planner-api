using Planner.Application.Abstractions.Trackers;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// Plan 22, step 5: what the issue creator does on a live site when it is asked for something the site does not have. Both requests fail at
/// the reading step, so <b>nothing is sent that writes</b> (checked in the log of the requests). Run with
/// <c>--filter-trait "Category=ManualJiraNegative"</c> and the settings of the other manual tests.
/// </summary>
[Trait("Category", "ManualJiraNegative")]
public class ManualJiraNegativeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static CreateIssueRequest Request(string projectKey)
        => new(projectKey, "Planner check: this issue must not be created", null, "NoSuchTypeOfPlanner", [], [], null);

    [ManualJiraFact]
    public async Task AnIssueTypeTheProjectDoesNotHave_IsRefusedBeforeAnythingIsSent()
    {
        using var harness = Harness.Create();

        var result = await harness.Creator.CreateIssueAsync(ManualJiraSettings.Connection!, Request(ManualJiraSettings.ProjectKey!), Ct);

        Say($"code: {result.Error?.Code}; extensions: {string.Join("; ", (result.Error?.Extensions ?? new Dictionary<string, object?>()).Select(e => $"{e.Key}={string.Join(',', (e.Value as IEnumerable<string>) ?? [])}"))}");
        result.Error!.Code.ShouldBe("tracker.issue_type_not_found");
        harness.Logs.Records.ShouldNotContain(record => record.Contains("POST", StringComparison.Ordinal));
    }

    [ManualJiraFact]
    public async Task AProjectThatDoesNotExist_IsNotFound_BeforeAnythingIsSent()
    {
        using var harness = Harness.Create();

        var result = await harness.Creator.CreateIssueAsync(ManualJiraSettings.Connection!, Request("ZZNOPE9"), Ct);

        Say($"code: {result.Error?.Code}");
        result.IsFailure.ShouldBeTrue();
        harness.Logs.Records.ShouldNotContain(record => record.Contains("POST", StringComparison.Ordinal));
    }
}
