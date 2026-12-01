using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planner.WebApi.IntegrationTests.Contract;

/// <summary>
/// The frozen contract (plan 11, 11.6). The build rewrites <c>openapi/planner.v1.json</c> every time, so by itself it guards nothing; the
/// reference lives apart, in <c>Snapshots/planner.v1.snapshot.json</c>, and changes only when a person decides it should.
/// </summary>
public class OpenApiSnapshotTests
{
    [Fact]
    public async Task TheGeneratedDocument_MatchesTheSnapshot()
    {
        var actual = await OpenApiContract.CanonicalTextAsync();

        if (OpenApiContract.UpdateRequested)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OpenApiContract.SnapshotPath)!);
            await File.WriteAllTextAsync(OpenApiContract.SnapshotPath, actual, new UTF8Encoding(false), TestContext.Current.CancellationToken);
            TestContext.Current.SendDiagnosticMessage("The OpenAPI snapshot was rewritten (UPDATE_SNAPSHOT=1): add an entry to docs/api-changelog.md.");
            return;
        }

        File.Exists(OpenApiContract.SnapshotPath).ShouldBeTrue($"there is no snapshot: run this test once with {OpenApiContract.UpdateVariable}=1");
        var expected = (await File.ReadAllTextAsync(OpenApiContract.SnapshotPath, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");

        if (actual != expected)
        {
            Assert.Fail(
                "The API contract has changed: review the difference, update the snapshot (run this test with the variable UPDATE_SNAPSHOT=1) " +
                "and add an entry to docs/api-changelog.md.\n" + Difference(expected, actual));
        }
    }

    [Fact]
    public async Task TheDocumentWrittenByTheBuild_IsTheSameAsTheOneTheApplicationServes()
    {
        // openapi/planner.v1.json is what the front end reads; it must not drift from the running application.
        var file = Path.Combine(TestSupport.RepositoryPaths.Root, "openapi", "planner.v1.json");
        var built = JsonNode.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken))!.AsObject();

        OpenApiContract.ToText(built).ShouldBe(await OpenApiContract.CanonicalTextAsync(), "run `dotnet build` so that the contract file is regenerated");
    }

    private static string Difference(string expected, string actual)
    {
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        var report = new StringBuilder();
        var shown = 0;

        for (var i = 0; i < Math.Max(expectedLines.Length, actualLines.Length) && shown < 12; i++)
        {
            var was = i < expectedLines.Length ? expectedLines[i] : "<end>";
            var now = i < actualLines.Length ? actualLines[i] : "<end>";
            if (was != now)
            {
                report.Append("line ").Append(i + 1).Append(": snapshot  ").Append(was.Trim())
                    .Append("\n          generated ").Append(now.Trim()).Append('\n');
                shown++;
            }
        }

        return report.ToString();
    }
}

/// <summary>Whether the contract is complete: what every operation says about its answers, examples, enums and secrets.</summary>
public partial class OpenApiCompletenessTests
{
    private static readonly string[] AnonymousOperations = ["getMeta", "register", "login", "refreshSession", "logout", "getSystemPing"];

    // The operations only a team lead may call (docs/architecture.md, "Roles"): they document 403.
    private static readonly string[] TeamLeadOperations =
    [
        "getForecastParameters", "updateForecastParameters", "deleteProject",
        "startSync", "listSyncRuns", "getDataQuality", "listMembers", "addMember", "changeMemberRole", "removeMember", "listAuditEntries",
        "getEstimationAnalytics", "listProjectTrackerLinks", "revokeTrackerLink", "getSyncSchedule", "updateSyncSchedule",
        "getDataCoverageAnalytics", "getSystemVsHumanAnalytics",
    ];

    private static readonly string[] OperationsWithExamples =
    [
        "login", "createConnection", "createProject", "createForecast", "recalculateForecast", "getDataQuality", "addMember",
        "getForecastParameters", "updateForecastParameters", "getForecastInputOptions",
        "updateConnectionSettings", "createForecastTrackerIssue", "createSprintPlan", "previewSprintPlan",
        "getBacklog", "createForecastFromBacklog", "createForecastsFromBacklog",
    ];

    private static async Task<(JsonObject Document, IReadOnlyList<OpenApiContract.Operation> Operations)> LoadAsync()
    {
        var document = await OpenApiContract.DocumentAsync();
        return (document, OpenApiContract.Operations(document));
    }

    [Fact]
    public async Task EveryOperation_HasAUniqueOperationIdAndATag()
    {
        var (_, operations) = await LoadAsync();

        operations.ShouldNotBeEmpty();
        operations.Select(operation => operation.Id).ShouldBeUnique();
        foreach (var operation in operations)
        {
            operation.Body["tags"].ShouldNotBeNull($"{operation.Method} {operation.Path} has no tags");
            operation.Body["tags"]!.AsArray().ShouldNotBeEmpty($"{operation.Method} {operation.Path} has no tags");
            OperationIdPattern().IsMatch(operation.Id).ShouldBeTrue($"{operation.Id} is not camelCase");
        }
    }

    [Fact]
    public async Task EveryOperationButTheAnonymousOnes_Documents401()
    {
        var (_, operations) = await LoadAsync();

        operations.Where(operation => !operation.IsSecured).Select(operation => operation.Id).Order()
            .ShouldBe(AnonymousOperations.Order(), "only these operations are open to anybody");
        foreach (var operation in operations.Where(operation => operation.IsSecured))
        {
            operation.Has("401").ShouldBeTrue($"{operation.Id} does not document 401");
        }
    }

    [Fact]
    public async Task EveryOperationOnAProjectOrAnotherResource_Documents404()
    {
        var (_, operations) = await LoadAsync();

        foreach (var operation in operations.Where(operation => operation.Path.Contains('{', StringComparison.Ordinal)))
        {
            operation.Has("404").ShouldBeTrue($"{operation.Id} ({operation.Path}) does not document 404");
        }

        foreach (var operation in operations.Where(operation => !operation.Path.Contains('{', StringComparison.Ordinal)))
        {
            operation.Has("404").ShouldBeFalse($"{operation.Id} has no resource to miss");
        }
    }

    [Fact]
    public async Task TheAdministrativeOperations_Document403_AndNoOtherDoes()
    {
        var (_, operations) = await LoadAsync();

        operations.Where(operation => operation.Has("403")).Select(operation => operation.Id).Order()
            .ShouldBe(TeamLeadOperations.Order());
    }

    [Fact]
    public async Task EveryOperationWithABody_Documents400()
    {
        var (_, operations) = await LoadAsync();

        foreach (var operation in operations.Where(operation => operation.HasRequestBody))
        {
            operation.Has("400").ShouldBeTrue($"{operation.Id} takes a body and does not document 400");
        }
    }

    [Fact]
    public async Task TheLimitedOperations_Document429_AndTheBigBodies413()
    {
        var (_, operations) = await LoadAsync();
        var byId = operations.ToDictionary(operation => operation.Id);

        foreach (var id in new[] { "register", "login", "refreshSession", "logout", "createForecast", "recalculateForecast", "linkForecast", "createForecastTrackerIssue", "searchIssues", "searchTrackerPersons", "startSync", "addMember", "previewSprintPlan", "getBacklog", "createForecastFromBacklog", "createForecastsFromBacklog" })
        {
            byId[id].Has("429").ShouldBeTrue($"{id} is rate limited and does not say so");
        }

        foreach (var id in new[] { "createForecast", "recalculateForecast", "createForecastTrackerIssue", "createSprintPlan", "updateSprintPlan", "previewSprintPlan", "createForecastFromBacklog", "createForecastsFromBacklog" })
        {
            byId[id].Has("413").ShouldBeTrue($"{id} has a lower limit on the body and does not say so");
        }
    }

    [Fact]
    public async Task TheMainOperations_HaveExamples()
    {
        var (_, operations) = await LoadAsync();
        var byId = operations.ToDictionary(operation => operation.Id);

        foreach (var id in OperationsWithExamples)
        {
            var operation = byId[id];
            var withExample = operation.Body.ToJsonString().Contains("\"example", StringComparison.Ordinal);
            withExample.ShouldBeTrue($"{id} has no example");
        }
    }

    [Fact]
    public async Task EveryEnumValue_IsCamelCase()
    {
        var (document, _) = await LoadAsync();

        var values = OpenApiContract.EnumValues(document).ToList();
        values.ShouldNotBeEmpty();
        values.Where(entry => !EnumValuePattern().IsMatch(entry.Value)).ShouldBeEmpty("contract C1: enums are camelCase strings");
    }

    [Fact]
    public async Task NoResponseCarriesAPasswordATokenOrASecretOfTheUser()
    {
        var (document, operations) = await LoadAsync();

        // The access token in the answer to sign-in is the one thing meant to be sent (it is named accessToken); nothing else of this kind is.
        string[] forbidden = ["password", "passwordHash", "token", "refreshToken", "secret", "credentials", "encryptedCredentials", "apiToken", "externalAccountId", "primaryPersonId", "personId"];

        foreach (var operation in operations)
        {
            foreach (var response in operation.Body["responses"]!.AsObject().Where(entry => entry.Key != "default"))
            {
                var names = OpenApiContract.PropertyNamesReachableFrom(document, response.Value);
                names.Intersect(forbidden, StringComparer.OrdinalIgnoreCase)
                    .ShouldBeEmpty($"{operation.Id} ({response.Key}) can return a field that must never be returned");
            }
        }
    }

    [GeneratedRegex("^[a-z][A-Za-z0-9]*$")]
    private static partial Regex OperationIdPattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9]*$")]
    private static partial Regex EnumValuePattern();
}
