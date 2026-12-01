using System.Text.Json;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.TrackerLinks;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 10, 10.4: the user confirms which tracker account is them; the team lead sees who has, and can revoke.</summary>
[Trait("UC", "UC-05")]
public class TrackerLinkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scene
    {
        public Scene()
        {
            World = new TrackerWorld();
            Connection = World.AddConnection();
            Project = World.AddProject(Connection);
            People = new InMemoryTrackerPersonRepository();
            Links = new FakeTrackerLinkQueries(People, World.Projects);
            Developer = World.AddUserAsMember(Project, "dev@example.com", ProjectRole.Developer, "Dana");
            Developer2 = World.AddUserAsMember(Project, "dev2@example.com", ProjectRole.Developer, "Eli");
        }

        public TrackerWorld World { get; }

        public TrackerConnection Connection { get; }

        public Project Project { get; }

        public InMemoryTrackerPersonRepository People { get; }

        public FakeTrackerLinkQueries Links { get; }

        public Abstractions.Security.UserInfo Developer { get; }

        public Abstractions.Security.UserInfo Developer2 { get; }

        public Guid TeamLead => World.UserId;

        public FakeProjectAccess AccessOf(Guid userId) => new(new FakeCurrentUser(userId), World.Projects);

        public PutTrackerLinkHandler Put(Guid userId)
            => new(AccessOf(userId), World.ProjectQueries, new FakeCurrentUser(userId), People, World.UnitOfWork, World.Audit, World.Time);

        public DeleteTrackerLinkHandler Delete(Guid userId)
            => new(AccessOf(userId), World.ProjectQueries, new FakeCurrentUser(userId), People, World.Audit);

        public GetTrackerLinkHandler Get(Guid userId)
            => new(AccessOf(userId), World.ProjectQueries, new FakeCurrentUser(userId), Links);

        public SearchTrackerPersonsHandler Search(Guid userId)
            => new(AccessOf(userId), new ProjectTrackerResolver(World.ProjectQueries, World.Connections, World.Adapters, World.Infos));

        public ListProjectTrackerLinksHandler List(Guid userId)
            => new(AccessOf(userId), Links, World.Identity);

        public RevokeTrackerLinkHandler Revoke(Guid userId)
            => new(AccessOf(userId), World.ProjectQueries, Links, People, World.Audit);

        public TrackerPerson Person(string accountId, bool bot = false)
        {
            var found = People.GetOrCreateAsync(Connection.Id, [accountId], bot ? [accountId] : [], World.Time.GetUtcNow(), CancellationToken.None).GetAwaiter().GetResult();
            return found[accountId];
        }

        public Task<Result<TrackerLinkDto>> PutAsync(Guid userId, string? accountId)
            => Put(userId).HandleAsync(new PutTrackerLinkCommand(Project.Id, accountId), Ct);
    }

    // ---- Putting ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_ClaimsTheAccount_AndRecordsOnlyTheProject()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");

        var result = await scene.PutAsync(scene.Developer.Id, "acc-1");

        result.Value.ShouldBe(new TrackerLinkDto(true));
        person.LinkedUserId.ShouldBe(scene.Developer.Id);
        var record = scene.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.TrackerLinkConfirmed);
        record.Details!.Keys.ShouldBe(["projectId"]);
        record.Details["projectId"].ShouldBe(scene.Project.Id);
        JsonSerializer.Serialize(record).ShouldNotContain("acc-1");
    }

    [Fact]
    public async Task Put_AnAccountTheImportHasNotSeen_IsCreatedAndLinked()
    {
        var scene = new Scene();

        var result = await scene.PutAsync(scene.Developer.Id, " acc-9 ");

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        scene.People.Items.Single().ExternalAccountId.ShouldBe("acc-9");
        scene.People.Items.Single().LinkedUserId.ShouldBe(scene.Developer.Id);
    }

    [Fact]
    public async Task Put_Bot_IsRefused_AndNobodyIsLinked()
    {
        var scene = new Scene();
        scene.Person("bot-automation", bot: true);

        var result = await scene.PutAsync(scene.Developer.Id, "bot-automation");

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["externalAccountId"].ShouldBe(["bot_account"]);
        scene.People.Items.ShouldAllBe(person => person.LinkedUserId == null);
        scene.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Put_AccountOfSomebodyElse_IsTaken_AndTheOwnerKeepsIt()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");
        (await scene.PutAsync(scene.Developer.Id, "acc-1")).IsSuccess.ShouldBeTrue();
        scene.World.Audit.Records.Clear();

        var result = await scene.PutAsync(scene.Developer2.Id, "acc-1");

        result.Error!.Code.ShouldBe("tracker_link.account_taken");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        person.LinkedUserId.ShouldBe(scene.Developer.Id);
        scene.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Put_AnotherAccount_LetsTheOldOneGo_AndWritesThatBeforeTakingTheNewOne()
    {
        var scene = new Scene();
        var first = scene.Person("acc-1");
        var second = scene.Person("acc-2");
        await scene.PutAsync(scene.Developer.Id, "acc-1");
        var flushes = scene.World.UnitOfWork.Flushes;

        var result = await scene.PutAsync(scene.Developer.Id, "acc-2");

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        first.LinkedUserId.ShouldBeNull();
        second.LinkedUserId.ShouldBe(scene.Developer.Id);
        scene.World.UnitOfWork.Flushes.ShouldBeGreaterThan(flushes);
    }

    [Fact]
    public async Task Put_TheSameAccountAgain_ChangesNothing_AndRecordsNothingMore()
    {
        var scene = new Scene();
        scene.Person("acc-1");
        await scene.PutAsync(scene.Developer.Id, "acc-1");
        scene.World.Audit.Records.Clear();
        var flushes = scene.World.UnitOfWork.Flushes;

        var again = await scene.PutAsync(scene.Developer.Id, "acc-1");

        again.Value.ShouldBe(new TrackerLinkDto(true));
        scene.World.Audit.Records.ShouldBeEmpty();
        scene.World.UnitOfWork.Flushes.ShouldBe(flushes);
    }

    [Fact]
    public async Task Put_Stranger_IsProjectNotFound()
    {
        var scene = new Scene();

        var result = await scene.PutAsync(Guid.NewGuid(), "acc-1");

        result.Error!.Code.ShouldBe("project.not_found");
        scene.People.Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("   ", "required")]
    public async Task PutValidator_MissingAccount_IsRequired(string? accountId, string code)
    {
        var result = await new PutTrackerLinkValidator().ValidateAsync(new PutTrackerLinkCommand(Guid.NewGuid(), accountId), Ct);

        result.Errors.Single().ErrorCode.ShouldBe(code);
    }

    [Fact]
    public async Task PutValidator_AccountLongerThanTheLimit_IsTooLong()
    {
        var accountId = new string('a', PutTrackerLinkValidator.MaxAccountIdLength + 1);

        var result = await new PutTrackerLinkValidator().ValidateAsync(new PutTrackerLinkCommand(Guid.NewGuid(), accountId), Ct);

        result.Errors.Single().ErrorCode.ShouldBe("too_long");
    }

    // ---- Reading and deleting ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_SaysOnlyWhetherTheUserIsLinked_NeverTheAccount()
    {
        var scene = new Scene();
        scene.Person("acc-1");
        await scene.PutAsync(scene.Developer.Id, "acc-1");

        var mine = await scene.Get(scene.Developer.Id).HandleAsync(new GetTrackerLinkQuery(scene.Project.Id), Ct);
        var other = await scene.Get(scene.Developer2.Id).HandleAsync(new GetTrackerLinkQuery(scene.Project.Id), Ct);

        mine.Value.ShouldBe(new TrackerLinkDto(true));
        other.Value.ShouldBe(new TrackerLinkDto(false));
        JsonSerializer.Serialize(mine.Value).ShouldNotContain("acc-1");
        typeof(TrackerLinkDto).GetProperties().Select(property => property.Name).ShouldBe(["Linked"]);
    }

    [Fact]
    public async Task Delete_LetsTheAccountGo_AndRecordsIt()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");
        await scene.PutAsync(scene.Developer.Id, "acc-1");
        scene.World.Audit.Records.Clear();

        var result = await scene.Delete(scene.Developer.Id).HandleAsync(new DeleteTrackerLinkCommand(scene.Project.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        person.LinkedUserId.ShouldBeNull();
        var record = scene.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.TrackerLinkRemoved);
        record.Details!.Keys.ShouldBe(["projectId"]);
    }

    [Fact]
    public async Task Delete_WithNothingLinked_IsOk_AndRecordsNothing()
    {
        var scene = new Scene();

        var result = await scene.Delete(scene.Developer.Id).HandleAsync(new DeleteTrackerLinkCommand(scene.Project.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        scene.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_OnlyTouchesTheCallersOwnAccount()
    {
        var scene = new Scene();
        var theirs = scene.Person("acc-1");
        scene.Person("acc-2");
        await scene.PutAsync(scene.Developer2.Id, "acc-1");

        await scene.Delete(scene.Developer.Id).HandleAsync(new DeleteTrackerLinkCommand(scene.Project.Id), Ct);

        theirs.LinkedUserId.ShouldBe(scene.Developer2.Id);
    }

    // ---- Searching --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("a", "too_short")]
    [InlineData(" a ", "too_short")]
    public async Task SearchValidator_ShortOrMissingText_IsRejected(string? q, string code)
    {
        var result = await new SearchTrackerPersonsValidator().ValidateAsync(new SearchTrackerPersonsQuery(Guid.NewGuid(), q), Ct);

        result.Errors.Single().ErrorCode.ShouldBe(code);
    }

    [Fact]
    public async Task SearchValidator_TextLimits_AreTwoAndAHundred()
    {
        var validator = new SearchTrackerPersonsValidator();

        (await validator.ValidateAsync(new SearchTrackerPersonsQuery(Guid.NewGuid(), "ab"), Ct)).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new SearchTrackerPersonsQuery(Guid.NewGuid(), new string('a', 100)), Ct)).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new SearchTrackerPersonsQuery(Guid.NewGuid(), new string('a', 101)), Ct)).Errors.Single().ErrorCode.ShouldBe("too_long");
    }

    [Fact]
    public async Task Search_ReturnsAccountAndNameOfPeople_BotsLeftOut_AtMostTwenty_AndStoresNothing()
    {
        var scene = new Scene();
        var hits = Enumerable.Range(1, 25).Select(n => new TrackerPersonHit($"acc-{n}", $"Person {n}", false))
            .Prepend(new TrackerPersonHit("bot-automation", "Automation", true))
            .ToList();
        scene.World.Adapter.PersonsResult = Result.Success<IReadOnlyList<TrackerPersonHit>>(hits);

        var result = await scene.Search(scene.Developer.Id).HandleAsync(new SearchTrackerPersonsQuery(scene.Project.Id, " Person "), Ct);

        result.Value.Count.ShouldBe(SearchTrackerPersonsHandler.MaxCandidates);
        result.Value.ShouldAllBe(candidate => candidate.ExternalAccountId != "bot-automation");
        result.Value[0].ShouldBe(new TrackerPersonCandidateDto("acc-1", "Person 1"));
        scene.World.Adapter.PersonQueries.ShouldBe(["Person"]);
        scene.People.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Search_UsesTheCredentialsOfTheProjectsConnection()
    {
        var scene = new Scene();

        await scene.Search(scene.Developer.Id).HandleAsync(new SearchTrackerPersonsQuery(scene.Project.Id, "Dana"), Ct);

        scene.World.Adapter.Seen.Single().BaseUrl.ShouldBe(TrackerWorld.JiraUrl);
    }

    [Fact]
    public async Task Search_TrackerFailure_IsReturnedAsIs()
    {
        var scene = new Scene();
        scene.World.Adapter.PersonsResult = TrackerErrors.Unavailable();

        var result = await scene.Search(scene.Developer.Id).HandleAsync(new SearchTrackerPersonsQuery(scene.Project.Id, "Dana"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
    }

    [Fact]
    public async Task Search_Stranger_IsProjectNotFound_AndTheTrackerIsNotAsked()
    {
        var scene = new Scene();

        var result = await scene.Search(Guid.NewGuid()).HandleAsync(new SearchTrackerPersonsQuery(scene.Project.Id, "Dana"), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        scene.World.Adapter.PersonQueries.ShouldBeEmpty();
    }

    // ---- The team lead ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task List_TeamLead_SeesWhoIsLinked_ByNameAndUserId_NeverTheAccount()
    {
        var scene = new Scene();
        scene.Person("acc-1");
        scene.Person("acc-2");
        await scene.PutAsync(scene.Developer.Id, "acc-1");
        await scene.PutAsync(scene.Developer2.Id, "acc-2");

        var result = await scene.List(scene.TeamLead).HandleAsync(new ListProjectTrackerLinksQuery(scene.Project.Id), Ct);

        result.Value.ShouldBe(
        [
            new TrackerLinkMemberDto(scene.Developer.Id, "Dana"),
            new TrackerLinkMemberDto(scene.Developer2.Id, "Eli"),
        ]);
        JsonSerializer.Serialize(result.Value).ShouldNotContain("acc-");
    }

    [Fact]
    public async Task List_Developer_IsForbidden()
    {
        var scene = new Scene();

        var result = await scene.List(scene.Developer.Id).HandleAsync(new ListProjectTrackerLinksQuery(scene.Project.Id), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Forbidden);
    }

    [Fact]
    public async Task Revoke_TeamLead_FreesTheAccount_AndRecordsThatItWasTheTeamLead()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");
        await scene.PutAsync(scene.Developer.Id, "acc-1");
        scene.World.Audit.Records.Clear();

        var result = await scene.Revoke(scene.TeamLead).HandleAsync(new RevokeTrackerLinkCommand(scene.Project.Id, scene.Developer.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        person.LinkedUserId.ShouldBeNull();
        var record = scene.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.TrackerLinkRemoved);
        record.Details!["byTeamLead"].ShouldBe(true);
        (await scene.PutAsync(scene.Developer2.Id, "acc-1")).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Revoke_Developer_IsForbidden_AndTheLinkStays()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");
        await scene.PutAsync(scene.Developer.Id, "acc-1");

        var result = await scene.Revoke(scene.Developer2.Id).HandleAsync(new RevokeTrackerLinkCommand(scene.Project.Id, scene.Developer.Id), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Forbidden);
        person.LinkedUserId.ShouldBe(scene.Developer.Id);
    }

    [Fact]
    public async Task Revoke_MemberWithoutALink_IsOk_AndRecordsNothing()
    {
        var scene = new Scene();

        var result = await scene.Revoke(scene.TeamLead).HandleAsync(new RevokeTrackerLinkCommand(scene.Project.Id, scene.Developer.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        scene.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Revoke_SomebodyWhoIsNotAMemberOfTheProject_IsLeftAlone()
    {
        var scene = new Scene();
        var person = scene.Person("acc-1");
        var outsider = Guid.NewGuid();
        person.LinkTo(outsider);

        var result = await scene.Revoke(scene.TeamLead).HandleAsync(new RevokeTrackerLinkCommand(scene.Project.Id, outsider), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        person.LinkedUserId.ShouldBe(outsider);
        scene.World.Audit.Records.ShouldBeEmpty();
    }
}
