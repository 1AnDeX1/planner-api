using System.Globalization;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Trackers.Contract.Tests;

/// <summary>
/// What every creator of issues must do, whatever the tracker (plan 15, ADR 0016). A subclass supplies the creator, the adapter of the
/// same tracker and a project of the demo dataset; the tests below are inherited as they are.
/// </summary>
[Trait("UC", "UC-10")]
public abstract class TrackerIssueCreatorContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ITrackerIssueCreator CreateCreator();

    protected abstract ITrackerAdapter CreateAdapter();

    protected abstract ConnectionInfo ValidConnection { get; }

    protected abstract IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios { get; }

    /// <summary>A project with the issue types and components below and keys numbered up to <see cref="HighestKeyNumber"/>.</summary>
    protected abstract string KnownProjectKey { get; }

    protected abstract int HighestKeyNumber { get; }

    protected abstract string KnownIssueType { get; }

    protected abstract string KnownComponent { get; }

    /// <summary>The address the creator gives for a key, or null when the tracker has no page to show.</summary>
    protected abstract Uri? ExpectedUrl(string key);

    private CreateIssueRequest Request(
        string? type = null, IReadOnlyList<string>? components = null, IReadOnlyList<string>? labels = null, int? estimate = null, string? project = null)
        => new(
            project ?? KnownProjectKey,
            "Add a discount code to the basket",
            "First paragraph.\n\nSecond paragraph.",
            type ?? KnownIssueType,
            components ?? [],
            labels ?? [],
            estimate);

    [Fact]
    public void Creator_IsOfTheTypeOfItsAdapter_AndTheAdapterSaysItCanCreate()
    {
        var adapter = CreateAdapter();

        CreateCreator().Type.ShouldBe(adapter.Type);
        adapter.Capabilities.CanCreateIssues.ShouldBeTrue();
    }

    [Fact]
    public async Task Create_GivesANewKeyOfTheProject_AboveEveryExistingOne_AndTheAddressOfTheIssue()
    {
        var result = await CreateCreator().CreateIssueAsync(ValidConnection, Request(components: [KnownComponent], labels: ["backend"], estimate: 90), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var created = result.Value;
        created.Key.ShouldStartWith(KnownProjectKey + "-");
        Number(created.Key).ShouldBeGreaterThan(HighestKeyNumber);
        created.Url.ShouldBe(ExpectedUrl(created.Key));
        created.SkippedComponents.ShouldBeEmpty();
        created.SanitizedLabels.ShouldBeEmpty();
        created.EstimateSkipped.ShouldBeFalse();
    }

    [Fact]
    public async Task Create_Twice_GivesTwoDifferentKeys()
    {
        var creator = CreateCreator();

        var first = await creator.CreateIssueAsync(ValidConnection, Request(), Ct);
        var second = await creator.CreateIssueAsync(ValidConnection, Request(), Ct);

        second.Value.Key.ShouldNotBe(first.Value.Key);
    }

    [Fact]
    public async Task Create_ATypeAndAComponentInAnotherCase_AreMatched()
    {
        var result = await CreateCreator().CreateIssueAsync(
            ValidConnection, Request(type: KnownIssueType.ToLowerInvariant(), components: [KnownComponent.ToUpperInvariant()]), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.SkippedComponents.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_AComponentTheProjectDoesNotHave_IsLeftOutAndNamed()
    {
        var result = await CreateCreator().CreateIssueAsync(ValidConnection, Request(components: [KnownComponent, "no such component"]), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.SkippedComponents.ShouldBe(["no such component"]);
    }

    [Fact]
    public async Task Create_LabelsWithWhitespace_AreSentWithUnderscores_AndNamed()
    {
        var result = await CreateCreator().CreateIssueAsync(ValidConnection, Request(labels: ["tech debt", "api"]), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.SanitizedLabels.ShouldBe(["tech_debt"]);
    }

    [Fact]
    public async Task Create_AnUnknownType_NamesTheTypesOfTheProject()
    {
        var result = await CreateCreator().CreateIssueAsync(ValidConnection, Request(type: "no such type"), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.IssueTypeNotFoundCode);
        result.Error.Type.ShouldBe(ErrorType.Validation);
        var available = result.Error.Extensions!["availableIssueTypes"].ShouldBeAssignableTo<IEnumerable<string>>()!.ToList();
        available.ShouldContain(KnownIssueType);
        available.ShouldNotContain("Sub-task");
    }

    [Fact]
    public async Task Create_AnUnknownProject_IsNotFound()
    {
        var result = await CreateCreator().CreateIssueAsync(ValidConnection, Request(project: "NOPE"), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.NotFoundCode);
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Create_FailureScenarios_ReturnTheAgreedCodeAndType()
    {
        foreach (var (connection, expectedCode) in FailureScenarios)
        {
            var result = await CreateCreator().CreateIssueAsync(connection, Request(), Ct);

            result.IsFailure.ShouldBeTrue(expectedCode);
            result.Error!.Code.ShouldBe(expectedCode);
            // A tracker that is down fails before anything is sent: never "unavailable", which would mean the issue may exist.
            var external = expectedCode is TrackerErrors.RequestNotSentCode or TrackerErrors.RateLimitedCode;
            result.Error.Type.ShouldBe(external ? ErrorType.ExternalService : ErrorType.Validation, expectedCode);
        }
    }

    [Fact]
    public async Task Create_CancelledBeforeAnythingIsSent_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => CreateCreator().CreateIssueAsync(ValidConnection, Request(), cancelled.Token));
    }

    private static int Number(string key) => int.Parse(key[(key.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);
}
