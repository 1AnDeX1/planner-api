using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Trackers.Contract.Tests;

/// <summary>
/// What every tracker adapter must do, whatever the tracker. A subclass supplies the adapter and the scenarios that
/// make it succeed or fail; the tests below are inherited as they are. The agreed failure codes and their types are in
/// docs/trackers.md and docs/adr/0006-tracker-port.md.
/// </summary>
public abstract class TrackerAdapterContractTests
{
    private static readonly Dictionary<string, ErrorType> CodeTypes = new()
    {
        [TrackerErrors.CredentialsRejectedCode] = ErrorType.Validation,
        [TrackerErrors.PermissionDeniedCode] = ErrorType.Validation,
        [TrackerErrors.NotFoundCode] = ErrorType.NotFound,
        [TrackerErrors.RateLimitedCode] = ErrorType.ExternalService,
        [TrackerErrors.UnavailableCode] = ErrorType.ExternalService,
        [TrackerErrors.BadResponseCode] = ErrorType.ExternalService,
    };

    private static readonly string[] WritingVerbs = ["Create", "Update", "Delete", "Add", "Set", "Post", "Put", "Remove", "Transition"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ITrackerAdapter CreateAdapter();

    /// <summary>The tracker type the adapter is registered for.</summary>
    protected abstract TrackerType ExpectedType { get; }

    /// <summary>A connection for which every call succeeds.</summary>
    protected abstract ConnectionInfo ValidConnection { get; }

    /// <summary>The key of a project that <see cref="ITrackerAdapter.ListProjectsAsync"/> returns for <see cref="ValidConnection"/>.</summary>
    protected abstract string KnownProjectKey { get; }

    /// <summary>
    /// The external id of an issue of <see cref="KnownProjectKey"/> that is not completed (the import asks for such issues to notice a
    /// reopening). The project must also hold more than one page of completed issues.
    /// </summary>
    protected abstract string KnownOpenIssueId { get; }

    /// <summary>The key of an issue of <see cref="KnownProjectKey"/> (completed or not). It contains a letter, so that a key in another case differs from it.</summary>
    protected abstract string KnownIssueKey { get; }

    /// <summary>A search text (at least 2 characters) that finds <see cref="KnownPersonAccountId"/> among the people who are not bots.</summary>
    protected abstract string KnownPersonQuery { get; }

    protected abstract string KnownPersonAccountId { get; }

    /// <summary>A search text and the account of a bot it finds, or <c>null</c> when the tracker has no bot to find.</summary>
    protected virtual (string Query, string AccountId)? KnownBot => null;

    /// <summary>Connections for which <see cref="ITrackerAdapter.TestConnectionAsync"/> fails, with the code it must return.</summary>
    protected abstract IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios { get; }

    [Fact]
    public void Type_IsTheRegisteredTrackerType()
        => CreateAdapter().Type.ShouldBe(ExpectedType);

    [Fact]
    public void Capabilities_AreConsistentWithThePort()
    {
        var capabilities = CreateAdapter().Capabilities;

        // The port has no sprint or link methods yet, so claiming them would be a lie.
        capabilities.SupportsSprints.ShouldBeFalse();
        capabilities.SupportsLinks.ShouldBeFalse();
        capabilities.MaxPageSize.ShouldBeInRange(1, 1000);
    }

    [Fact]
    public async Task TestConnection_ValidConnection_Succeeds()
    {
        var result = await CreateAdapter().TestConnectionAsync(ValidConnection, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldNotBeNull();
    }

    [Fact]
    public async Task TestConnection_FailureScenarios_ReturnTheAgreedCodeAndType()
    {
        FailureScenarios.ShouldNotBeEmpty();

        foreach (var (connection, expectedCode) in FailureScenarios)
        {
            var result = await CreateAdapter().TestConnectionAsync(connection, Ct);

            result.IsFailure.ShouldBeTrue(expectedCode);
            result.Error!.Code.ShouldBe(expectedCode);
            CodeTypes.ShouldContainKey(expectedCode);
            result.Error.Type.ShouldBe(CodeTypes[expectedCode], expectedCode);
        }
    }

    [Fact]
    public async Task FailureScenarios_NeverProduceUnauthorizedOrForbidden()
    {
        foreach (var (connection, _) in FailureScenarios)
        {
            var result = await CreateAdapter().TestConnectionAsync(connection, Ct);

            // A tracker's 401 or 403 must not look like the end of the user's own session.
            result.Error!.Type.ShouldNotBe(ErrorType.Unauthorized);
            result.Error.Type.ShouldNotBe(ErrorType.Forbidden);
        }
    }

    [Fact]
    public async Task ListProjects_ReturnsDistinctProjects()
    {
        var result = await CreateAdapter().ListProjectsAsync(ValidConnection, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldNotBeEmpty();
        result.Value.Select(project => project.ExternalId).ShouldBeUnique();
        result.Value.Select(project => project.Key).ShouldBeUnique();
        result.Value.ShouldAllBe(project => !string.IsNullOrWhiteSpace(project.Key) && !string.IsNullOrWhiteSpace(project.Name));
        result.Value.Select(project => project.Key).ShouldContain(KnownProjectKey);
    }

    [Fact]
    public async Task ListStatuses_KnownProject_ReturnsDistinctStatusesWithValidCategoriesAndConsecutivePositions()
    {
        var result = await CreateAdapter().ListStatusesAsync(ValidConnection, KnownProjectKey, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldNotBeEmpty();
        result.Value.Select(status => status.ExternalId).ShouldBeUnique();
        result.Value.ShouldAllBe(status => Enum.IsDefined(status.Category) && !string.IsNullOrWhiteSpace(status.Name));

        var positions = result.Value.Where(status => status.Position is not null).Select(status => status.Position!.Value).Order().ToArray();
        positions.Zip(positions.Skip(1)).ShouldAllBe(pair => pair.Second == pair.First + 1);
    }

    [Fact]
    public async Task ListStatuses_UnknownProject_IsNotFound()
    {
        var result = await CreateAdapter().ListStatusesAsync(ValidConnection, "NO-SUCH-PROJECT-KEY", Ct);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(TrackerErrors.NotFoundCode);
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public void BuildIssueUrl_IsAbsoluteAndPointsAtTheIssue()
    {
        var url = CreateAdapter().BuildIssueUrl(ValidConnection, KnownProjectKey, $"{KnownProjectKey}-42");

        url.IsAbsoluteUri.ShouldBeTrue();
        url.ToString().ShouldContain($"{KnownProjectKey}-42");
    }

    [Fact]
    public async Task Cancellation_IsNotTurnedIntoAResult()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateAdapter().ListProjectsAsync(ValidConnection, cancelled.Token));
    }

    [Fact]
    public void Credentials_NeverPrintTheirSecrets()
    {
        if (ValidConnection.Credentials is ApiTokenCredentials token)
        {
            token.ToString().ShouldNotContain(token.Token);
            ValidConnection.ToString().ShouldNotContain(token.Token);
        }
    }

    [Fact]
    public void Adapter_OffersNoWriteOperations()
    {
        // The port is read-only: nothing in it creates, changes or deletes data in a tracker.
        var writing = typeof(ITrackerAdapter).GetMethods()
            .Select(method => method.Name)
            .Where(name => WritingVerbs.Any(verb => name.StartsWith(verb, StringComparison.Ordinal)));

        writing.ShouldBeEmpty();
    }

    // ---- Completed issues and their history (plan 05)

    [Fact]
    public async Task ListCompletedIssueIds_Pages_UniteIntoAllCompletedIssuesWithoutDuplicates()
    {
        var adapter = CreateAdapter();

        var ids = await AllCompletedIds(adapter);
        var issues = await Fetch(adapter, ids);

        ids.ShouldNotBeEmpty();
        ids.ShouldBeUnique();
        issues.Select(issue => issue.ExternalId).Order().ShouldBe(ids.Order());
        issues.ShouldAllBe(issue => issue.CurrentStatusCategory == TrackerCategory.Done);
    }

    [Fact]
    public async Task ListCompletedIssueIds_EveryPageIsWithinTheMaximumPageSize_AndTheLastOneHasNoToken()
    {
        var adapter = CreateAdapter();
        var pageSizes = new List<int>();
        string? token = null;
        string? lastToken;

        do
        {
            var page = await adapter.ListCompletedIssueIdsAsync(ValidConnection, KnownProjectKey, null, token, Ct);
            page.IsSuccess.ShouldBeTrue(page.Error?.Code);
            pageSizes.Add(page.Value.Ids.Count);
            lastToken = page.Value.NextPageToken;
            token = lastToken;
            pageSizes.Count.ShouldBeLessThan(1000, "the paging does not end");
        }
        while (token is not null);

        pageSizes.ShouldAllBe(size => size <= adapter.Capabilities.MaxPageSize);
        lastToken.ShouldBeNull();
    }

    [Fact]
    public async Task ListCompletedIssueIds_UpdatedSince_GivesExactlyTheIssuesUpdatedFromThen_InOrder()
    {
        var adapter = CreateAdapter();
        var all = await AllCompletedIds(adapter);
        var byId = (await Fetch(adapter, all)).ToDictionary(issue => issue.ExternalId);

        // Order is (UpdatedAt, ExternalId), the ids compared as ordinal strings.
        var keys = all.Select(id => (byId[id].UpdatedAt, Id: id)).ToArray();
        keys.ShouldBe(keys.OrderBy(key => key.UpdatedAt).ThenBy(key => key.Id, StringComparer.Ordinal));

        var since = byId[all[all.Count * 6 / 10]].UpdatedAt;
        var recent = await AllCompletedIds(adapter, since);

        recent.ShouldNotBeEmpty();
        recent.Count.ShouldBeLessThan(all.Count);
        recent.ShouldBe(all.Where(id => byId[id].UpdatedAt >= since));
    }

    [Fact]
    public async Task GetIssuesWithHistory_ReturnsTheRequestedFoundIssues_AndSkipsTheMissingOnes()
    {
        var adapter = CreateAdapter();
        var ids = (await AllCompletedIds(adapter)).Take(5).ToArray();

        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, [.. ids, "no-such-issue-id-1", "no-such-issue-id-2"], Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Select(issue => issue.ExternalId).Order().ShouldBe(ids.Order());
    }

    [Fact]
    public async Task GetIssuesWithHistory_MoreIdsThanOnePage_AreAllReturned()
    {
        var adapter = CreateAdapter();
        var ids = (await AllCompletedIds(adapter)).Take(250).ToArray();

        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, ids, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Select(issue => issue.ExternalId).Order().ShouldBe(ids.Order());
        ids.Length.ShouldBeGreaterThan(adapter.Capabilities.MaxPageSize, "the contract data must hold more completed issues than a page");
    }

    [Fact]
    public async Task GetIssuesWithHistory_OpenIssues_AreReturnedWhenAsked_AndNeverListedAsCompleted()
    {
        var adapter = CreateAdapter();

        var completed = await AllCompletedIds(adapter);
        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, [KnownOpenIssueId], Ct);

        completed.ShouldNotContain(KnownOpenIssueId);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var issue = result.Value.ShouldHaveSingleItem();
        issue.CurrentStatusCategory.ShouldNotBe(TrackerCategory.Done);
        AssertIssueInvariants(issue);
    }

    [Fact]
    public async Task TrackerIssue_AndItsChanges_KeepTheRulesOfThePort()
    {
        var adapter = CreateAdapter();
        var ids = (await AllCompletedIds(adapter)).Take(250).Append(KnownOpenIssueId).ToArray();

        var issues = await Fetch(adapter, ids);

        issues.ShouldNotBeEmpty();
        issues.Select(issue => issue.Key).ShouldBeUnique();
        foreach (var issue in issues)
        {
            AssertIssueInvariants(issue);
        }
    }

    [Fact]
    public async Task NewMethods_UnknownProject_AreNotFound()
    {
        var adapter = CreateAdapter();

        var ids = await adapter.ListCompletedIssueIdsAsync(ValidConnection, "NO-SUCH-PROJECT-KEY", null, null, Ct);
        var issues = await adapter.GetIssuesWithHistoryAsync(ValidConnection, "NO-SUCH-PROJECT-KEY", ["1"], Ct);

        foreach (var result in new Result[] { ids, issues })
        {
            result.IsFailure.ShouldBeTrue();
            result.Error!.Code.ShouldBe(TrackerErrors.NotFoundCode);
            result.Error.Type.ShouldBe(ErrorType.NotFound);
        }
    }

    [Fact]
    public async Task NewMethods_FailureScenarios_ReturnTheAgreedCodeAndType()
    {
        foreach (var (connection, expectedCode) in FailureScenarios)
        {
            var adapter = CreateAdapter();
            var ids = await adapter.ListCompletedIssueIdsAsync(connection, KnownProjectKey, null, null, Ct);
            var issues = await adapter.GetIssuesWithHistoryAsync(connection, KnownProjectKey, [KnownOpenIssueId], Ct);

            foreach (var result in new Result[] { ids, issues })
            {
                result.IsFailure.ShouldBeTrue(expectedCode);
                result.Error!.Code.ShouldBe(expectedCode);
                result.Error.Type.ShouldBe(CodeTypes[expectedCode], expectedCode);
            }
        }
    }

    [Fact]
    public async Task NewMethods_Cancellation_IsNotTurnedIntoAResult()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var adapter = CreateAdapter();

        await Should.ThrowAsync<OperationCanceledException>(
            () => adapter.ListCompletedIssueIdsAsync(ValidConnection, KnownProjectKey, null, null, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(
            () => adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, [KnownOpenIssueId], cancelled.Token));
    }

    // ---- One issue by key and the search for people (plan 10)

    [Fact]
    public async Task GetIssueByKey_KnownKey_ReturnsTheIssueWithTheRulesOfThePort()
    {
        var result = await CreateAdapter().GetIssueByKeyAsync(ValidConnection, KnownProjectKey, KnownIssueKey, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var issue = result.Value.ShouldNotBeNull();
        issue.Key.ShouldBe(KnownIssueKey);
        AssertIssueInvariants(issue);
    }

    [Fact]
    public async Task GetIssueByKey_KeyInAnotherCase_FindsTheSameIssue()
    {
        var adapter = CreateAdapter();
        var exact = await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, KnownIssueKey, Ct);

        var lower = await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, KnownIssueKey.ToLowerInvariant(), Ct);
        var upper = await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, KnownIssueKey.ToUpperInvariant(), Ct);

        lower.Value.ShouldNotBeNull().ExternalId.ShouldBe(exact.Value!.ExternalId);
        upper.Value.ShouldNotBeNull().ExternalId.ShouldBe(exact.Value.ExternalId);
    }

    [Fact]
    public async Task GetIssueByKey_OpenAndCompletedIssuesAlike_AreFound()
    {
        var adapter = CreateAdapter();
        var open = (await adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, [KnownOpenIssueId], Ct)).Value.Single();
        var completedId = (await AllCompletedIds(adapter)).First();
        var completed = (await Fetch(adapter, [completedId])).Single();

        var foundOpen = await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, open.Key, Ct);
        var foundCompleted = await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, completed.Key, Ct);

        foundOpen.Value.ShouldNotBeNull().CurrentStatusCategory.ShouldNotBe(TrackerCategory.Done);
        foundCompleted.Value.ShouldNotBeNull().CurrentStatusCategory.ShouldBe(TrackerCategory.Done);
    }

    [Fact]
    public async Task GetIssueByKey_UnknownKey_IsOkWithNothing()
    {
        var result = await CreateAdapter().GetIssueByKeyAsync(ValidConnection, KnownProjectKey, $"{KnownProjectKey}-99999999", Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldBeNull();
    }

    [Fact]
    public async Task GetIssueByKey_UnknownProject_IsNotFound()
    {
        var result = await CreateAdapter().GetIssueByKeyAsync(ValidConnection, "NO-SUCH-PROJECT-KEY", "NO-SUCH-PROJECT-KEY-1", Ct);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(TrackerErrors.NotFoundCode);
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task FindPersons_EmptyOrShortQuery_FindsNobody()
    {
        var adapter = CreateAdapter();

        foreach (var query in new[] { string.Empty, " ", "a", " a " })
        {
            var result = await adapter.FindPersonsAsync(ValidConnection, query, Ct);

            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            result.Value.ShouldBeEmpty($"query '{query}'");
        }
    }

    [Fact]
    public async Task FindPersons_KnownText_FindsTheAccount_AnyCase()
    {
        var adapter = CreateAdapter();

        foreach (var query in new[] { KnownPersonQuery, KnownPersonQuery.ToUpperInvariant(), KnownPersonQuery.ToLowerInvariant() })
        {
            var result = await adapter.FindPersonsAsync(ValidConnection, query, Ct);

            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            result.Value.Select(hit => hit.ExternalAccountId).ShouldContain(KnownPersonAccountId, query);
            result.Value.Count.ShouldBeLessThanOrEqualTo(20);
            result.Value.ShouldAllBe(hit => !string.IsNullOrWhiteSpace(hit.ExternalAccountId) && !string.IsNullOrWhiteSpace(hit.DisplayName));
            result.Value.Select(hit => hit.ExternalAccountId).ShouldBeUnique();
        }
    }

    [Fact]
    public async Task FindPersons_SameQueryTwice_GivesTheSameOrder()
    {
        var adapter = CreateAdapter();

        var first = await adapter.FindPersonsAsync(ValidConnection, KnownPersonQuery, Ct);
        var second = await adapter.FindPersonsAsync(ValidConnection, KnownPersonQuery, Ct);

        second.Value.ShouldBe(first.Value);
    }

    [Fact]
    public async Task FindPersons_Bot_IsMarkedAsABot_AndAPersonIsNot()
    {
        var adapter = CreateAdapter();
        var person = (await adapter.FindPersonsAsync(ValidConnection, KnownPersonQuery, Ct)).Value.Single(hit => hit.ExternalAccountId == KnownPersonAccountId);
        person.IsBot.ShouldBeFalse();

        if (KnownBot is { } bot)
        {
            var found = await adapter.FindPersonsAsync(ValidConnection, bot.Query, Ct);

            found.Value.Single(hit => hit.ExternalAccountId == bot.AccountId).IsBot.ShouldBeTrue();
        }
    }

    [Fact]
    public void TrackerPersonHit_CarriesNothingButTheAccountTheNameAndTheBotFlag()
        => typeof(TrackerPersonHit).GetProperties().Select(property => property.Name).Order()
            .ShouldBe(["DisplayName", "ExternalAccountId", "IsBot"]);

    [Fact]
    public async Task NewMethodsOfPlan10_FailureScenarios_ReturnTheAgreedCodeAndType()
    {
        foreach (var (connection, expectedCode) in FailureScenarios)
        {
            var adapter = CreateAdapter();
            var issue = await adapter.GetIssueByKeyAsync(connection, KnownProjectKey, KnownIssueKey, Ct);
            var people = await adapter.FindPersonsAsync(connection, KnownPersonQuery, Ct);

            foreach (var result in new Result[] { issue, people })
            {
                result.IsFailure.ShouldBeTrue(expectedCode);
                result.Error!.Code.ShouldBe(expectedCode);
                result.Error.Type.ShouldBe(CodeTypes[expectedCode], expectedCode);
            }
        }
    }

    [Fact]
    public async Task NewMethodsOfPlan10_Cancellation_IsNotTurnedIntoAResult()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var adapter = CreateAdapter();

        await Should.ThrowAsync<OperationCanceledException>(
            () => adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, KnownIssueKey, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(
            () => adapter.FindPersonsAsync(ValidConnection, KnownPersonQuery, cancelled.Token));
    }

    private static bool IsInvariantNumberOrNull(string? text)
        => text is null
            || decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _);

    private async Task<List<string>> AllCompletedIds(ITrackerAdapter adapter, DateTimeOffset? updatedSince = null)
    {
        var ids = new List<string>();
        string? token = null;
        var pages = 0;

        do
        {
            var page = await adapter.ListCompletedIssueIdsAsync(ValidConnection, KnownProjectKey, updatedSince, token, Ct);
            page.IsSuccess.ShouldBeTrue(page.Error?.Code);
            ids.AddRange(page.Value.Ids);
            token = page.Value.NextPageToken;
            (++pages).ShouldBeLessThan(1000, "the paging does not end");
        }
        while (token is not null);

        return ids;
    }

    private async Task<IReadOnlyList<TrackerIssue>> Fetch(ITrackerAdapter adapter, IReadOnlyList<string> ids)
    {
        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, KnownProjectKey, ids, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    /// <summary>The rules of the normalized model that the import relies on (plan 05, 5.1).</summary>
    private static void AssertIssueInvariants(TrackerIssue issue)
    {
        var key = issue.Key;

        issue.ExternalId.ShouldNotBeNullOrWhiteSpace(key);
        key.ShouldNotBeNullOrWhiteSpace();
        issue.IssueType.ShouldNotBeNullOrWhiteSpace(key);
        issue.Summary.ShouldNotBeNull(key);
        issue.DescriptionPlain.ShouldNotBeNull(key);
        issue.Components.ShouldNotBeNull(key);
        issue.Labels.ShouldNotBeNull(key);
        issue.BotAccountIds.ShouldNotBeNull(key);
        issue.Snapshot.ShouldNotBeNull(key);
        Enum.IsDefined(issue.SnapshotQuality).ShouldBeTrue(key);
        Enum.IsDefined(issue.CurrentStatusCategory).ShouldBeTrue(key);
        issue.CurrentStatus.ExternalId.ShouldNotBeNullOrWhiteSpace(key);
        issue.InitialStatus.ExternalId.ShouldNotBeNullOrWhiteSpace(key);

        // Instants are UTC (agreement C2) and the history is in order.
        issue.CreatedAt.Offset.ShouldBe(TimeSpan.Zero, key);
        issue.UpdatedAt.Offset.ShouldBe(TimeSpan.Zero, key);
        issue.UpdatedAt.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, key);
        issue.Changes.ShouldAllBe(change => change.At.Offset == TimeSpan.Zero, key);
        issue.Changes.Select(change => change.At).ShouldBe(issue.Changes.Select(change => change.At).Order(), key);
        issue.Changes.ShouldAllBe(change => change.At >= issue.CreatedAt, key);

        issue.Changes.ShouldAllBe(change => TrackerFields.All.Contains(change.Field) && !string.IsNullOrEmpty(change.FieldId), key);

        // The status chain: initial -> ... -> current, each step starting where the previous one ended.
        var expectedFrom = issue.InitialStatus.ExternalId;
        foreach (var move in issue.Changes.Where(change => change.Field == TrackerFields.Status))
        {
            move.FromId.ShouldBe(expectedFrom, key);
            move.ToId.ShouldNotBeNullOrWhiteSpace(key);
            expectedFrom = move.ToId!;
        }

        expectedFrom.ShouldBe(issue.CurrentStatus.ExternalId, key);

        // Assignee: an account id or null ("unassigned"); story points: an invariant number or null.
        issue.Changes.Where(change => change.Field == TrackerFields.Assignee)
            .ShouldAllBe(change => change.ToId == null || change.ToId.Length > 0, key);
        issue.Changes.Where(change => change.Field == TrackerFields.StoryPoints)
            .ShouldAllBe(change => IsInvariantNumberOrNull(change.To), key);

        // The initial assignee: when the history has assignee changes, the first one starts from him (nobody assigned yet is null); without
        // changes he is whoever has been assigned since creation (Jira logs no assignment made at creation), so there is nothing to compare.
        if (issue.Changes.FirstOrDefault(change => change.Field == TrackerFields.Assignee) is { } firstAssignee)
        {
            issue.InitialAssigneeId.ShouldBe(firstAssignee.FromId, key);
        }

        // No people: only opaque account ids, never a name or an email address.
        var accountIds = issue.Changes.Select(change => change.AuthorId)
            .Concat(issue.Changes.Where(change => change.Field == TrackerFields.Assignee).SelectMany(change => new[] { change.FromId, change.ToId }))
            .Concat(issue.BotAccountIds)
            .Append(issue.InitialAssigneeId)
            .Where(id => id is not null);
        accountIds.ShouldAllBe(id => !id!.Contains('@') && !id.Contains(' '), key);
    }
}
