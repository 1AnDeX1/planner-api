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

    /// <summary>
    /// A project with open issues and no sprints. <see cref="KnownProjectKey"/> must have more than five open issues, some of them in a running
    /// sprint and some not.
    /// </summary>
    protected abstract string ProjectWithoutSprintsKey { get; }

    // ---- The open issues (plan 17)

    private async Task<TrackerBacklogPage> Search(
        ITrackerAdapter adapter, BacklogScope scope = BacklogScope.Backlog, string? text = null, int offset = 0, int limit = 100, string? project = null)
    {
        var result = await adapter.SearchOpenIssuesAsync(
            ValidConnection, project ?? KnownProjectKey, new BacklogQuery(scope, text, offset, limit), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_AreTheNotDoneOnes_InOrder_WithTheirCurrentFields()
    {
        var adapter = CreateAdapter();

        var page = await Search(adapter);
        var completed = (await Fetch(adapter, (await AllCompletedIds(adapter)).Take(50).ToArray())).Select(issue => issue.Key);

        page.Issues.Count.ShouldBeGreaterThan(5);
        page.HasMore.ShouldBeFalse();
        page.Issues.Select(issue => issue.Key).ShouldBeUnique();
        page.Issues.Select(issue => issue.Position).ShouldBe(Enumerable.Range(1, page.Issues.Count));
        page.Issues.Select(issue => issue.Key).Intersect(completed).ShouldBeEmpty();
        foreach (var issue in page.Issues)
        {
            issue.Key.ShouldStartWith(KnownProjectKey + "-");
            issue.Summary.ShouldNotBeNullOrWhiteSpace();
            issue.IssueType.ShouldNotBeNullOrWhiteSpace();
            issue.Status.ShouldNotBeNullOrWhiteSpace();
            issue.DescriptionPlain.ShouldNotBeNull();
            issue.Components.ShouldNotBeNull();
            issue.Labels.ShouldNotBeNull();
            (issue.OriginalEstimateMinutes ?? 1).ShouldBeGreaterThan(0);
        }
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_AreFoundByKeyToo_WithTheSameFields_AndNotDone()
    {
        var adapter = CreateAdapter();
        var listed = (await Search(adapter, limit: 3)).Issues;

        foreach (var item in listed)
        {
            var issue = (await adapter.GetIssueByKeyAsync(ValidConnection, KnownProjectKey, item.Key, Ct)).Value.ShouldNotBeNull();

            issue.IsDone.ShouldBeFalse();
            issue.Summary.ShouldBe(item.Summary);
            issue.DescriptionPlain.ShouldBe(item.DescriptionPlain);
            issue.IssueType.ShouldBe(item.IssueType);
            issue.Components.ShouldBe(item.Components);
            issue.Labels.ShouldBe(item.Labels);
            issue.OriginalEstimateMinutes.ShouldBe(item.OriginalEstimateMinutes);
        }
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_PagesByOffsetAndLimit_UniteIntoTheWholeBacklog()
    {
        var adapter = CreateAdapter();
        var all = (await Search(adapter)).Issues;
        var paged = new List<TrackerBacklogIssue>();
        var offset = 0;
        TrackerBacklogPage page;

        do
        {
            page = await Search(adapter, offset: offset, limit: 7);
            page.Issues.Count.ShouldBeLessThanOrEqualTo(7);
            paged.AddRange(page.Issues);
            offset += 7;
            offset.ShouldBeLessThan(10_000, "the paging does not end");
        }
        while (page.HasMore);

        paged.Select(issue => (issue.Key, issue.Position)).ShouldBe(all.Select(issue => (issue.Key, issue.Position)));
        (await Search(adapter, offset: all.Count)).Issues.ShouldBeEmpty();
        (await Search(adapter, offset: all.Count - 1, limit: 1)).HasMore.ShouldBeFalse();
        (await Search(adapter, limit: 1)).HasMore.ShouldBeTrue();
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_ALimitAboveThePageSize_IsCutToIt()
    {
        var adapter = CreateAdapter();

        var page = await Search(adapter, limit: 1000);

        page.Issues.Count.ShouldBeLessThanOrEqualTo(adapter.Capabilities.MaxPageSize);
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_OfTheActiveSprint_AreAProperSubset_WithTheNameOfTheSprint()
    {
        var adapter = CreateAdapter();
        var all = (await Search(adapter)).Issues.Select(issue => issue.Key).ToList();

        var sprint = (await Search(adapter, BacklogScope.ActiveSprint)).Issues;

        sprint.ShouldNotBeEmpty();
        sprint.Count.ShouldBeLessThan(all.Count);
        sprint.Select(issue => issue.Key).ShouldBeSubsetOf(all);
        sprint.ShouldAllBe(issue => !string.IsNullOrWhiteSpace(issue.SprintName));
        sprint.Select(issue => issue.Key).ShouldBe(all.Where(key => sprint.Any(issue => issue.Key == key)));
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_Text_KeepsTheTitlesWithTheWords_InAnyCase()
    {
        var adapter = CreateAdapter();
        var all = (await Search(adapter)).Issues;
        var word = all[0].Summary.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(item => item.Length).First();

        var found = (await Search(adapter, text: word.ToUpperInvariant())).Issues;

        found.Select(issue => issue.Key).ShouldContain(all[0].Key);
        found.ShouldAllBe(issue => issue.Summary.Contains(word, StringComparison.OrdinalIgnoreCase));
        found.Select(issue => issue.Position).ShouldBe(Enumerable.Range(1, found.Count));
        (await Search(adapter, text: "zzzznotawordzzzz")).Issues.ShouldBeEmpty();
    }

    [Theory]
    [Trait("UC", "UC-12")]
    [InlineData("\"")]
    [InlineData("\\")]
    [InlineData("*)(~?:")]
    [InlineData("' OR 1=1 --")]
    [InlineData("a\" OR project = \"SMALL")]
    public async Task OpenIssues_SpecialCharacters_NeverBreakTheSearchOrWidenIt(string text)
    {
        var adapter = CreateAdapter();

        var found = (await Search(adapter, text: text)).Issues;

        found.ShouldAllBe(issue => issue.Key.StartsWith(KnownProjectKey + "-", StringComparison.Ordinal));
        found.Count.ShouldBeLessThan((await Search(adapter)).Issues.Count);
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_OfAProjectWithoutSprints_AreListed_ButItHasNoActiveSprint()
    {
        var adapter = CreateAdapter();

        var backlog = await Search(adapter, project: ProjectWithoutSprintsKey);
        var sprint = await adapter.SearchOpenIssuesAsync(
            ValidConnection, ProjectWithoutSprintsKey, new BacklogQuery(BacklogScope.ActiveSprint, null, 0, 50), Ct);

        backlog.Issues.ShouldNotBeEmpty();
        backlog.Issues.ShouldAllBe(issue => issue.SprintName == null);
        sprint.IsFailure.ShouldBeTrue();
        sprint.Error!.Code.ShouldBe(TrackerErrors.SprintScopeUnsupportedCode);
        sprint.Error.Type.ShouldBe(ErrorType.Validation);
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public async Task OpenIssues_UnknownProject_FailureScenarios_AndCancellation_BehaveLikeEveryOtherCall()
    {
        var query = new BacklogQuery(BacklogScope.Backlog, null, 0, 10);

        var unknown = await CreateAdapter().SearchOpenIssuesAsync(ValidConnection, "NO-SUCH-PROJECT-KEY", query, Ct);
        unknown.Error.ShouldNotBeNull().Code.ShouldBe(TrackerErrors.NotFoundCode);

        foreach (var (connection, expectedCode) in FailureScenarios)
        {
            var result = await CreateAdapter().SearchOpenIssuesAsync(connection, KnownProjectKey, query, Ct);

            result.IsFailure.ShouldBeTrue(expectedCode);
            result.Error!.Code.ShouldBe(expectedCode);
            result.Error.Type.ShouldBe(CodeTypes[expectedCode], expectedCode);
        }

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateAdapter().SearchOpenIssuesAsync(ValidConnection, KnownProjectKey, query, cancelled.Token));
    }

    [Fact]
    [Trait("UC", "UC-12")]
    public void BacklogModels_CarryNothingAboutPeople_AndTheQueryNeverPrintsItsText()
    {
        typeof(TrackerBacklogIssue).GetProperties().Select(property => property.Name).Order().ShouldBe(
            ["Components", "DescriptionPlain", "IssueType", "Key", "Labels", "OriginalEstimateMinutes", "Position", "SprintName", "Status", "Summary"]);
        new BacklogQuery(BacklogScope.Backlog, "secret words", 0, 10).ToString().ShouldNotContain("secret");
    }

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

        // The port has no link methods, so claiming them would be a lie; sprints are a part of the search of the open issues.
        capabilities.SupportsLinks.ShouldBeFalse();
        capabilities.SupportsBacklog.ShouldBeTrue();
        capabilities.SupportsSprints.ShouldBeTrue();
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
        issues.ShouldAllBe(issue => issue.IsDone && issue.CompletedAt != null);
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
        issue.IsDone.ShouldBeFalse();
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

        foundOpen.Value.ShouldNotBeNull().IsDone.ShouldBeFalse();
        foundCompleted.Value.ShouldNotBeNull().IsDone.ShouldBeTrue();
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
        // Done is the tracker's own flag; the completion date comes with it and only with it, and is not before the creation.
        (issue.CompletedAt is not null).ShouldBe(issue.IsDone && issue.CompletedAt is not null, key);
        if (issue.CompletedAt is { } completedAt)
        {
            issue.IsDone.ShouldBeTrue(key);
            completedAt.Offset.ShouldBe(TimeSpan.Zero, key);
            completedAt.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, key);
        }

        // The only time the tracker gives: the total logged and the estimate, in whole minutes above zero when present (nothing by author).
        if (issue.TimeSpentMinutes is { } spent)
        {
            spent.ShouldBeGreaterThan(0, key);
        }

        if (issue.OriginalEstimateMinutes is { } estimate)
        {
            estimate.ShouldBeGreaterThan(0, key);
        }

        // Instants are UTC (agreement C2) and the history is in order.
        issue.CreatedAt.Offset.ShouldBe(TimeSpan.Zero, key);
        issue.UpdatedAt.Offset.ShouldBe(TimeSpan.Zero, key);
        issue.UpdatedAt.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, key);
        issue.Changes.ShouldAllBe(change => change.At.Offset == TimeSpan.Zero, key);
        issue.Changes.Select(change => change.At).ShouldBe(issue.Changes.Select(change => change.At).Order(), key);
        issue.Changes.ShouldAllBe(change => change.At >= issue.CreatedAt, key);

        issue.Changes.ShouldAllBe(change => TrackerFields.All.Contains(change.Field) && !string.IsNullOrEmpty(change.FieldId), key);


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
