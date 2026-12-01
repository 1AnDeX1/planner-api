using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>Plan 10, test 8: "which tracker account is me": picking, claiming, revoking.</summary>
[Collection(FeedbackTestGroup.Name)]
[Trait("UC", "UC-05")]
public class TrackerLinkApiTests
{
    private readonly FeedbackFixture _fixture;

    public TrackerLinkApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Mine(FeedbackWorld w) => $"/api/v1/me/tracker-links/{w.ProjectId}";

    private static string Project(FeedbackWorld w) => $"/api/v1/projects/{w.ProjectId}/tracker-links";

    private static Task<HttpResponseMessage> Put(FeedbackWorld w, Registered user, string? accountId)
        => w.SendAsync(user, HttpMethod.Put, Mine(w), new { externalAccountId = accountId });

    private async Task<List<(Guid? LinkedUserId, string Account, bool Bot)>> PeopleAsync(FeedbackWorld w)
        => await _fixture.Factory.QueryAsync(async db =>
        {
            var rows = await db.TrackerPeople.AsNoTracking()
                .Where(person => db.Projects.Any(project => project.Id == w.ProjectId && project.ConnectionId == person.ConnectionId))
                .Select(person => new { person.LinkedUserId, person.ExternalAccountId, person.IsBot })
                .ToListAsync(Ct);
            return rows.Select(row => (row.LinkedUserId, row.ExternalAccountId, row.IsBot)).ToList();
        });

    [DockerFact]
    public async Task SearchPickClaim_ADeveloperFindsTheirAccountByNameAndConfirmsIt()
    {
        var w = await _fixture.NewWorldAsync(2);
        var dev = w.Developers[0];

        using var found = await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates?q=Olena")).ExpectAsync(HttpStatusCode.OK);
        var candidate = found.RootElement.EnumerateArray().Single();
        candidate.GetProperty("externalAccountId").GetString().ShouldBe("acc-1");
        candidate.GetProperty("displayName").GetString().ShouldBe("Olena Kovalenko");
        candidate.EnumerateObject().Select(property => property.Name).Order().ShouldBe(["displayName", "externalAccountId"]);

        using var before = await (await w.SendAsync(dev, HttpMethod.Get, Mine(w))).ExpectAsync(HttpStatusCode.OK);
        before.RootElement.GetProperty("linked").GetBoolean().ShouldBeFalse();

        using var claimed = await (await Put(w, dev, "acc-1")).ExpectAsync(HttpStatusCode.OK);
        claimed.RootElement.GetProperty("linked").GetBoolean().ShouldBeTrue();

        // What the user is told afterwards: that it is linked, and nothing else.
        var raw = await (await w.SendAsync(dev, HttpMethod.Get, Mine(w))).BodyAsync();
        using var after = JsonDocument.Parse(raw);
        after.RootElement.GetProperty("linked").GetBoolean().ShouldBeTrue();
        after.RootElement.EnumerateObject().Select(property => property.Name).ShouldBe(["linked"]);
        raw.ShouldNotContain("acc-1");

        // The same account again: nothing changes.
        (await (await Put(w, dev, "acc-1")).ExpectAsync(HttpStatusCode.OK)).Dispose();
        (await PeopleAsync(w)).Where(person => person.LinkedUserId == dev.UserId).Select(person => person.Account).ShouldBe(["acc-1"]);
    }

    [DockerFact]
    public async Task SearchOfPeople_HidesBots_AndChecksTheLengthOfTheText()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];

        using var bots = await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates?q=Automation")).ExpectAsync(HttpStatusCode.OK);
        bots.RootElement.GetArrayLength().ShouldBe(0);

        using var many = await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates?q=acc")).ExpectAsync(HttpStatusCode.OK);
        many.RootElement.EnumerateArray().Select(item => item.GetProperty("externalAccountId").GetString()).ShouldBe(["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"]);

        await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates?q=a")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "q", "too_short");
        await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates?q={new string('a', 101)}")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "q", "too_long");
        await (await w.SendAsync(dev, HttpMethod.Get, $"{Mine(w)}/candidates")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "q", "required");
    }

    [DockerFact]
    public async Task AccountOfAnotherUser_IsTaken_UntilATeamLeadRevokesIt()
    {
        var w = await _fixture.NewWorldAsync(2);
        var (first, second) = (w.Developers[0], w.Developers[1]);
        await w.LinkAccountAsync(first, "acc-1");

        await (await Put(w, second, "acc-1")).AssertProblemAsync(HttpStatusCode.Conflict, "tracker_link.account_taken");

        // The team lead sees who has a link (not which account) ...
        var listed = await (await w.SendAsync(w.Lead, HttpMethod.Get, Project(w))).BodyAsync();
        using (var json = JsonDocument.Parse(listed))
        {
            json.RootElement.EnumerateArray().Select(item => item.GetProperty("userId").GetGuid()).ShouldBe([first.UserId]);
            json.RootElement.EnumerateArray().Single().EnumerateObject().Select(property => property.Name).Order().ShouldBe(["displayName", "userId"]);
        }

        System.Text.RegularExpressions.Regex.IsMatch(listed, @"\bacc-\d\b").ShouldBeFalse("an account id (a generated id may end a segment with acc, so whole words are looked for)");

        // ... a developer may not look or revoke ...
        await (await w.SendAsync(second, HttpMethod.Get, Project(w))).AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        await (await w.SendAsync(second, HttpMethod.Delete, $"{Project(w)}/{first.UserId}")).AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        (await PeopleAsync(w)).Single(person => person.Account == "acc-1").LinkedUserId.ShouldBe(first.UserId);

        // ... the team lead may, and then the second user can claim the account.
        (await w.SendAsync(w.Lead, HttpMethod.Delete, $"{Project(w)}/{first.UserId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PeopleAsync(w)).Single(person => person.Account == "acc-1").LinkedUserId.ShouldBeNull();
        (await (await Put(w, second, "acc-1")).ExpectAsync(HttpStatusCode.OK)).Dispose();
        (await PeopleAsync(w)).Single(person => person.Account == "acc-1").LinkedUserId.ShouldBe(second.UserId);
    }

    [DockerFact]
    public async Task Bot_CannotBeClaimed()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        (await PeopleAsync(w)).Single(person => person.Account == "bot-automation").Bot.ShouldBeTrue("the import flags the bot of the demo tracker");

        await (await Put(w, dev, "bot-automation")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalAccountId", "bot_account");

        (await PeopleAsync(w)).ShouldAllBe(person => person.LinkedUserId == null);
    }

    [DockerFact]
    public async Task ClaimingAnotherAccount_LetsTheFirstOneGo()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        await w.LinkAccountAsync(dev, "acc-1");

        await w.LinkAccountAsync(dev, "acc-2");

        (await PeopleAsync(w)).Where(person => person.LinkedUserId == dev.UserId).Select(person => person.Account).ShouldBe(["acc-2"]);
        // ... and the first is free for somebody else.
        await w.LinkAccountAsync(w.Lead, "acc-1");
    }

    [DockerFact]
    public async Task OwnLink_CanBeDeleted_AndDeletingNothingIsFine()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        await w.LinkAccountAsync(dev, "acc-3");

        (await w.SendAsync(dev, HttpMethod.Delete, Mine(w))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await w.SendAsync(dev, HttpMethod.Delete, Mine(w))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await PeopleAsync(w)).ShouldAllBe(person => person.LinkedUserId == null);
    }

    [DockerFact]
    public async Task Stranger_SeesNoProject_Anywhere()
    {
        var w = await _fixture.NewWorldAsync();
        var stranger = await w.World.Client.RegisterAsync();

        await (await w.SendAsync(stranger, HttpMethod.Get, $"{Mine(w)}/candidates?q=Olena")).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(stranger, HttpMethod.Get, Mine(w))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await Put(w, stranger, "acc-1")).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(stranger, HttpMethod.Delete, Mine(w))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(stranger, HttpMethod.Get, Project(w))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(stranger, HttpMethod.Delete, $"{Project(w)}/{w.Developers[0].UserId}")).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await PeopleAsync(w)).ShouldAllBe(person => person.LinkedUserId == null);
    }

    [DockerFact]
    public async Task Revoke_OfAUserWhoIsNotInTheProject_ChangesNothing()
    {
        var w = await _fixture.NewWorldAsync();
        var other = await w.World.Client.RegisterAsync();

        var response = await w.SendAsync(w.Lead, HttpMethod.Delete, $"{Project(w)}/{other.UserId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [DockerFact]
    public async Task PutValidation_MissingAndTooLongAccount()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];

        await (await Put(w, dev, null)).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalAccountId", "required");
        await (await Put(w, dev, new string('x', 201))).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalAccountId", "too_long");
    }
}
