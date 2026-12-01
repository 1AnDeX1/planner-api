using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>Plan 09, tests 8 and 13: the members of a project from adding to removing, and what each role may see.</summary>
[Collection(AdminTestGroup.Name)]
[Trait("UC", "UC-08")]
public class MembersApiTests
{
    private readonly AdminFixture _fixture;

    public MembersApiTests(AdminFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Forbidden = "project.team_lead_required";

    [DockerFact]
    public async Task Members_FromAddingToRemoving_FollowTheRulesOfThePlan()
    {
        var factory = _fixture.Factory;
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");
        var lead = world.User;
        var dev2 = await world.Client.RegisterAsync(displayName: "Dev Two");

        // The address is matched in any case; the answer carries the normalized one.
        var added = await world.SendAsync(HttpMethod.Post, "/members", new { email = dev2.Email.ToUpperInvariant(), role = "developer" });
        using (var json = await added.ExpectAsync(HttpStatusCode.Created))
        {
            json.RootElement.GetProperty("userId").GetGuid().ShouldBe(dev2.UserId);
            json.RootElement.GetProperty("email").GetString().ShouldBe(dev2.Email);
            json.RootElement.GetProperty("displayName").GetString().ShouldBe("Dev Two");
            json.RootElement.GetProperty("role").GetString().ShouldBe("developer");
            json.RootElement.GetProperty("addedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
            AdminSupport.ShouldNotExposePeople(json);
        }

        // She sees the project, and may forecast ...
        using (var me = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/me", dev2.AccessToken)).ExpectAsync(HttpStatusCode.OK))
        {
            var membership = me.RootElement.GetProperty("memberships").EnumerateArray().Single();
            membership.GetProperty("projectId").GetGuid().ShouldBe(world.ProjectId);
            membership.GetProperty("role").GetString().ShouldBe("developer");
        }

        Guid forecastId;
        using (var created = await (await AdminSupport.CreateForecastAsync(world, dev2.AccessToken)).ExpectAsync(HttpStatusCode.Created))
        {
            forecastId = created.RootElement.GetProperty("id").GetGuid();
        }

        // ... but nothing of the administration.
        await AssertAdministrationForbiddenAsync(world, dev2.AccessToken);

        // Privacy: what a developer sees of the project carries no email of anyone else.
        var seenByDeveloper = new List<string>
        {
            await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/me", dev2.AccessToken)).BodyAsync(),
            await (await world.SendAsync(HttpMethod.Get, string.Empty, null, dev2.AccessToken)).BodyAsync(),
            await (await world.SendAsync(HttpMethod.Get, "/facets", null, dev2.AccessToken)).BodyAsync(),
            await (await world.SendAsync(HttpMethod.Get, $"/forecasts/{forecastId}", null, dev2.AccessToken)).BodyAsync(),
        };
        seenByDeveloper.ShouldAllBe(body => !body.Contains(lead.Email, StringComparison.OrdinalIgnoreCase));

        // The team lead's list: team leads first, then by name; this is the only place with addresses.
        using (var list = await (await world.SendAsync(HttpMethod.Get, "/members")).ExpectAsync(HttpStatusCode.OK))
        {
            var members = list.RootElement.EnumerateArray().ToArray();
            members.Select(m => m.GetProperty("userId").GetGuid()).ShouldBe([lead.UserId, dev2.UserId]);
            members.Select(m => m.GetProperty("role").GetString()).ShouldBe(["teamLead", "developer"]);
            members.Select(m => m.GetProperty("email").GetString()).ShouldBe([lead.Email, dev2.Email]);
            AdminSupport.ShouldNotExposePeople(list);
        }

        // Promoted: the administration is hers.
        using (var promoted = await (await world.SendAsync(HttpMethod.Put, $"/members/{dev2.UserId}", new { role = "teamLead" })).ExpectAsync(HttpStatusCode.OK))
        {
            promoted.RootElement.GetProperty("role").GetString().ShouldBe("teamLead");
        }

        (await world.SendAsync(HttpMethod.Get, "/members", null, dev2.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Get, "/audit", null, dev2.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Back to developer (the same role again is a quiet success).
        (await world.SendAsync(HttpMethod.Put, $"/members/{dev2.UserId}", new { role = "developer" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Put, $"/members/{dev2.UserId}", new { role = "developer" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Get, "/members", null, dev2.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Removed: the project is gone from her view, her forecast stays in the database.
        (await world.SendAsync(HttpMethod.Delete, $"/members/{dev2.UserId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using (var me = await (await SyncWorld.SendAsync(world.Client, HttpMethod.Get, "/api/v1/me", dev2.AccessToken)).ExpectAsync(HttpStatusCode.OK))
        {
            me.RootElement.GetProperty("memberships").GetArrayLength().ShouldBe(0);
        }

        await (await world.SendAsync(HttpMethod.Get, string.Empty, null, dev2.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await world.SendAsync(HttpMethod.Get, "/forecasts", null, dev2.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await world.SendAsync(HttpMethod.Get, $"/forecasts/{forecastId}", null, dev2.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await factory.QueryAsync(db => db.Predictions.AsNoTracking().CountAsync(p => p.ProjectId == world.ProjectId && p.CreatedByUserId == dev2.UserId, Ct)))
            .ShouldBe(1, "the forecast of a removed member is kept");

        // Added back: the forecast is hers again.
        (await world.SendAsync(HttpMethod.Post, "/members", new { email = dev2.Email, role = "developer" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        using (var back = await (await world.SendAsync(HttpMethod.Get, $"/forecasts/{forecastId}", null, dev2.AccessToken)).ExpectAsync(HttpStatusCode.OK))
        {
            back.RootElement.GetProperty("id").GetGuid().ShouldBe(forecastId);
        }
    }

    [DockerFact]
    public async Task Members_TheOnlyTeamLead_CanNeitherBeLoweredNorRemoved()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");

        await (await world.SendAsync(HttpMethod.Put, $"/members/{world.User.UserId}", new { role = "developer" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, "member.last_team_lead");
        await (await world.SendAsync(HttpMethod.Delete, $"/members/{world.User.UserId}"))
            .AssertProblemAsync(HttpStatusCode.Conflict, "member.last_team_lead");

        // Still the team lead; with a second one the first may step down, and then the second is the last.
        var second = await AdminSupport.AddMemberAsync(world, "teamLead", "Second");
        (await world.SendAsync(HttpMethod.Put, $"/members/{world.User.UserId}", new { role = "developer" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await (await world.SendAsync(HttpMethod.Delete, $"/members/{second.UserId}", token: second.AccessToken))
            .AssertProblemAsync(HttpStatusCode.Conflict, "member.last_team_lead");

        // A team lead may remove themselves when another team lead stays.
        (await world.SendAsync(HttpMethod.Put, $"/members/{world.User.UserId}", new { role = "teamLead" }, second.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Delete, $"/members/{second.UserId}", token: second.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await (await world.SendAsync(HttpMethod.Get, "/members", null, second.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
    }

    [DockerFact]
    public async Task Members_UnknownAddressDuplicateAndBadInput_AreRefusedWithTheirCodes()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        var dev = await AdminSupport.AddMemberAsync(world, "developer");

        await (await world.SendAsync(HttpMethod.Post, "/members", new { email = $"nobody-{Guid.NewGuid():N}@example.com", role = "developer" }))
            .AssertProblemAsync(HttpStatusCode.NotFound, "member.user_not_found");
        await (await world.SendAsync(HttpMethod.Post, "/members", new { email = dev.Email.ToUpperInvariant(), role = "teamLead" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, "member.already_exists");

        await (await world.SendAsync(HttpMethod.Post, "/members", new { email = "not-an-address", role = "developer" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "email", "invalid_format");
        await (await world.SendAsync(HttpMethod.Post, "/members", new { role = "developer" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "email", "required");
        await (await world.SendAsync(HttpMethod.Post, "/members", new { email = dev.Email }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "role", "required");
        await (await world.SendAsync(HttpMethod.Post, "/members", new { email = dev.Email, role = "admin" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "role", "invalid");
        await (await world.SendAsync(HttpMethod.Put, $"/members/{dev.UserId}", new { role = "TeamLead" }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "role", "invalid");
        await (await world.SendAsync(HttpMethod.Put, $"/members/{Guid.NewGuid()}", new { role = "developer" }))
            .AssertProblemAsync(HttpStatusCode.NotFound, "member.not_found");
        await (await world.SendAsync(HttpMethod.Delete, $"/members/{Guid.NewGuid()}"))
            .AssertProblemAsync(HttpStatusCode.NotFound, "member.not_found");

        // The failed attempts changed nothing.
        using var members = await (await world.SendAsync(HttpMethod.Get, "/members")).ExpectAsync(HttpStatusCode.OK);
        members.RootElement.GetArrayLength().ShouldBe(2);
        members.RootElement.EnumerateArray().Single(m => m.GetProperty("userId").GetGuid() == dev.UserId).GetProperty("role").GetString().ShouldBe("developer");
    }

    [DockerFact]
    public async Task Members_AStrangerGetsNotFoundOnEveryFunction_AndNothingChanges()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        var stranger = await world.Client.RegisterAsync();

        foreach (var (method, path, body) in AdministrationCalls())
        {
            await (await world.SendAsync(method, path, body, stranger.AccessToken)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        }

        // The project and its team lead are untouched.
        using var members = await (await world.SendAsync(HttpMethod.Get, "/members")).ExpectAsync(HttpStatusCode.OK);
        members.RootElement.GetArrayLength().ShouldBe(1);
    }

    [DockerFact]
    public async Task Members_WithoutSigningIn_IsUnauthorized()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");

        var response = await SyncWorld.SendAsync(world.Client, HttpMethod.Get, $"/api/v1/projects/{world.ProjectId}/members", token: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static async Task AssertAdministrationForbiddenAsync(SyncWorld world, string token)
    {
        foreach (var (method, path, body) in AdministrationCalls())
        {
            await (await world.SendAsync(method, path, body, token)).AssertProblemAsync(HttpStatusCode.Forbidden, Forbidden);
        }
    }

    /// <summary>One valid call to every administrative function.</summary>
    private static IEnumerable<(HttpMethod Method, string Path, object? Body)> AdministrationCalls()
    {
        yield return (HttpMethod.Get, "/members", null);
        yield return (HttpMethod.Post, "/members", new { email = "someone@example.com", role = "developer" });
        yield return (HttpMethod.Put, $"/members/{Guid.NewGuid()}", new { role = "developer" });
        yield return (HttpMethod.Delete, $"/members/{Guid.NewGuid()}", null);
        yield return (HttpMethod.Patch, "/forecast-parameters", new { nCl = 12 });
        yield return (HttpMethod.Get, "/audit", null);
        yield return (HttpMethod.Delete, string.Empty, new { confirmKey = "SMALL" });
    }

    [DockerFact]
    public async Task Members_ResponsesNeverNameThePeopleWhoWorkedOnIssues()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await AdminSupport.AddMemberAsync(world, "developer");

        foreach (var path in new[] { "/members", "/audit" })
        {
            using var json = await (await world.SendAsync(HttpMethod.Get, path)).ExpectAsync(HttpStatusCode.OK);
            AdminSupport.ShouldNotExposePeople(json);
        }
    }
}
