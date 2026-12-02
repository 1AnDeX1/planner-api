using System.Text;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Contract;

/// <summary>
/// <c>docs/api.md</c>: the table of every endpoint, produced from the OpenAPI document and not by hand, so that it cannot say what the
/// code does not. The role and the plan are not in the document; they are kept here, and an operation that is not listed fails the test
/// (a new endpoint cannot appear without somebody saying who may call it).
/// </summary>
public class ApiDocumentTests
{
    private const string Anyone = "anyone";
    private const string User = "signed-in user";
    private const string Member = "project member";
    private const string Author = "author of the forecast";
    private const string Owner = "owner of the connection";
    private const string TeamLead = "team lead";
    private const string PlanOwner = "owner of the plan";

    private static readonly Dictionary<string, (string Role, string Plan)> Facts = new(StringComparer.Ordinal)
    {
        ["getSystemPing"] = (Anyone, "01"),
        ["getMeta"] = (Anyone, "02"),
        ["register"] = (Anyone, "02"),
        ["login"] = (Anyone, "02"),
        ["refreshSession"] = (Anyone, "02"),
        ["logout"] = (Anyone, "02"),
        ["getMe"] = (User, "02"),
        ["listConnections"] = (Owner, "03"),
        ["createConnection"] = (User, "03"),
        ["testConnection"] = (Owner, "03"),
        ["replaceConnectionCredentials"] = (Owner, "03"),
        ["deleteConnection"] = (Owner, "03"),
        ["listConnectionProjects"] = (Owner, "03"),
        ["createProject"] = (Owner, "03"),
        ["listProjects"] = (User, "03"),
        ["getProject"] = (Member, "03"),
        ["startSync"] = (TeamLead, "06"),
        ["listSyncRuns"] = (TeamLead, "06"),
        ["getDataQuality"] = (TeamLead, "06"),
        ["getFacets"] = (Member, "06"),
        ["searchIssues"] = (Member, "07"),
        ["getIssue"] = (Member, "07"),
        ["getForecastInputOptions"] = (Member, "07"),
        ["createForecast"] = (Member, "07"),
        ["listForecasts"] = (Author, "07"),
        ["getForecast"] = (Author, "07"),
        ["recalculateForecast"] = (Author, "07"),
        ["listMembers"] = (TeamLead, "09"),
        ["addMember"] = (TeamLead, "09"),
        ["changeMemberRole"] = (TeamLead, "09"),
        ["removeMember"] = (TeamLead, "09"),
        ["getForecastParameters"] = (TeamLead, "09"),
        ["updateForecastParameters"] = (TeamLead, "09"),
        ["deleteProject"] = (TeamLead, "09"),
        ["listAuditEntries"] = (TeamLead, "09"),
        ["linkForecast"] = (Author, "10"),
        ["unlinkForecast"] = (Author, "10"),
        ["getMyAccuracy"] = (User, "10"),
        ["getTrust"] = (Member, "10"),
        ["getEstimationAnalytics"] = (TeamLead, "10"),
        ["searchTrackerPersons"] = (Member, "10"),
        ["getTrackerLink"] = (Member, "10"),
        ["putTrackerLink"] = (Member, "10"),
        ["deleteTrackerLink"] = (Member, "10"),
        ["listProjectTrackerLinks"] = (TeamLead, "10"),
        ["revokeTrackerLink"] = (TeamLead, "10"),
        ["updateConnectionSettings"] = (Owner, "15"),
        ["createForecastTrackerIssue"] = (Author, "15"),
        ["listSprintPlans"] = (PlanOwner, "16"),
        ["createSprintPlan"] = (Member, "16"),
        ["previewSprintPlan"] = (Member, "16"),
        ["getSprintPlan"] = (PlanOwner, "16"),
        ["updateSprintPlan"] = (PlanOwner, "16"),
        ["recomputeSprintPlan"] = (PlanOwner, "16"),
        ["deleteSprintPlan"] = (PlanOwner, "16"),
        ["getBacklog"] = (Member, "17"),
        ["createForecastFromBacklog"] = (Member, "17"),
        ["createForecastsFromBacklog"] = (Member, "17"),
        ["getSyncSchedule"] = (TeamLead, "18"),
        ["updateSyncSchedule"] = (TeamLead, "18"),
        ["getCalibrationAnalytics"] = (Member, "18"),
        ["getTypeAnalytics"] = (Member, "18"),
        ["getDataCoverageAnalytics"] = (TeamLead, "18"),
        ["getSystemVsHumanAnalytics"] = (TeamLead, "18"),
        ["exportForecasts"] = (Author, "18"),
        ["getProjectOverview"] = (Member, "18"),
    };

    private static readonly string[] MethodOrder = ["get", "post", "put", "patch", "delete"];

    private static string Render(IReadOnlyList<OpenApiContract.Operation> operations)
    {
        var text = new StringBuilder();
        text.Append("# API endpoints\n\n");
        text.Append("<!-- Generated from the OpenAPI document by `ApiDocumentTests` (tests/Planner.WebApi.IntegrationTests/Contract). Do not edit by hand: ");
        text.Append("change the code, run the test with UPDATE_SNAPSHOT=1, commit the result. -->\n\n");
        text.Append("All paths are under `/api/v1`. The contract itself is `openapi/planner.v1.json`; errors are problem details with a stable `code` ([error-codes.md](error-codes.md)). ");
        text.Append("*Role* is who may call the operation (membership and role are checked in the use case; anybody else gets `404`, or `403` when they are a member without the role). ");
        text.Append("*Limit* is the rate-limit policy ([operations.md](operations.md)).\n\n");
        text.Append("| Method | Path | operationId | Role | Plan | Limit |\n|---|---|---|---|---|---|\n");

        foreach (var operation in operations
                     .OrderBy(operation => operation.Path, StringComparer.Ordinal)
                     .ThenBy(operation => Array.IndexOf(MethodOrder, operation.Method)))
        {
            var (role, plan) = Facts[operation.Id];
            var path = operation.Path.Replace("/api/v1", string.Empty, StringComparison.Ordinal);
            text.Append("| ").Append(operation.Method.ToUpperInvariant())
                .Append(" | `").Append(path).Append("` | `").Append(operation.Id).Append("` | ")
                .Append(role).Append(" | ").Append(plan).Append(" | ").Append(Limit(operation)).Append(" |\n");
        }

        text.Append('\n').Append(operations.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" operations.\n");
        return text.ToString();
    }

    private static string Limit(OpenApiContract.Operation operation) => operation.Id switch
    {
        "register" or "login" or "refreshSession" or "logout" => "auth (by address)",
        "createForecast" or "recalculateForecast" or "linkForecast" or "createForecastTrackerIssue" or "searchIssues" or "searchTrackerPersons" or "getBacklog" or "createForecastFromBacklog" or "createForecastsFromBacklog" => "forecast (by user)",
        "startSync" => "sync (by user)",
        "previewSprintPlan" => "sprintPreview (by user)",
        "addMember" => "admin (by user)",
        _ => "global",
    };

    [Fact]
    public async Task EveryOperation_HasItsRoleAndPlanRecorded()
    {
        var operations = OpenApiContract.Operations(await OpenApiContract.DocumentAsync());

        operations.Select(operation => operation.Id).Except(Facts.Keys).ShouldBeEmpty("an endpoint needs its role and plan in ApiDocumentTests.Facts");
        Facts.Keys.Except(operations.Select(operation => operation.Id)).ShouldBeEmpty("a recorded operation does not exist any more");
    }

    [Fact]
    public async Task DocsApiMd_IsTheOneGeneratedFromTheContract()
    {
        var path = RepositoryPaths.Docs("api.md");
        Assert.SkipUnless(File.Exists(path) || OpenApiContract.UpdateRequested, "docs/api.md is not in this checkout");
        var generated = Render(OpenApiContract.Operations(await OpenApiContract.DocumentAsync()));

        if (OpenApiContract.UpdateRequested)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, generated, new UTF8Encoding(false), TestContext.Current.CancellationToken);
            return;
        }

        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n")
            .ShouldBe(generated, $"docs/api.md is out of date: run this test with {OpenApiContract.UpdateVariable}=1");
    }
}
