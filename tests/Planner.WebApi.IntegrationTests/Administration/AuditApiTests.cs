using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Administration;

/// <summary>Plan 09, test 11: the journal of administrative actions, and what it never shows.</summary>
[Collection(AdminTestGroup.Name)]
public class AuditApiTests(AdminFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] PrivatePrefixes = ["prediction.", "analog.", "tracker_link."];

    [DockerFact]
    public async Task Audit_ListsTheAdministrativeActionsNewestFirst_AndHidesWhatIsPrivate()
    {
        var factory = fixture.Factory;
        var world = await AdminSupport.ImportedAsync(factory, "SMALL");
        var other = await SyncWorld.SetUpAsync(factory, "SMALL");

        var dev = await AdminSupport.AddMemberAsync(world, "developer");
        (await world.SendAsync(HttpMethod.Put, "/complexity-mapping", new { rules = new[] { new { from = 0, to = 3, level = 2 }, new { from = 5, to = 13, level = 8 } } }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 5 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 5 })).StatusCode.ShouldBe(HttpStatusCode.OK); // nothing changed: no entry

        // The forecasts of the people are private: a forecast, and its recalculation with an analog left out.
        Guid forecastId;
        using (var forecast = await (await AdminSupport.CreateForecastAsync(world)).ExpectAsync(HttpStatusCode.Created))
        {
            forecastId = forecast.RootElement.GetProperty("id").GetGuid();
            if (forecast.RootElement.GetProperty("analogs").GetArrayLength() > 0)
            {
                var analog = forecast.RootElement.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
                (await world.SendAsync(
                        HttpMethod.Post,
                        $"/forecasts/{forecastId}/recalculate",
                        new { excluded = new[] { new { issueId = analog, reason = "anomaly", note = "one-off" } } }))
                    .StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }

        // An entry about linking a tracker account (plan 10 will write them) is in the table but must not come out.
        await factory.QueryAsync(async db =>
        {
            db.AuditLog.Add(AuditEntry.Create(DateTimeOffset.UtcNow, world.User.UserId, world.ProjectId, AuditActions.TrackerLinkConfirmed, "tracker_person", Guid.NewGuid().ToString(), null, null));
            return await db.SaveChangesAsync(Ct);
        });

        var stored = await factory.QueryAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ProjectId == world.ProjectId).Select(e => e.Action).ToListAsync(Ct));
        stored.ShouldContain(AuditActions.PredictionCreated, "the forecast is in the table (direct SQL) ...");
        stored.ShouldContain(AuditActions.TrackerLinkConfirmed);

        string listBody;
        using (var list = await (await world.SendAsync(HttpMethod.Get, "/audit?pageSize=100")).ExpectAsync(HttpStatusCode.OK))
        {
            listBody = list.RootElement.GetRawText();
            var items = list.RootElement.GetProperty("items").EnumerateArray().ToArray();

            // ... and not in the journal; what is there is in reverse order of time.
            items.Select(item => item.GetProperty("action").GetString()).ShouldBe(
                ["parameters.changed", "complexity_mapping.changed", "member.added", "sync.requested", "project.created"]);
            items.Select(item => item.GetProperty("at").GetDateTimeOffset()).ShouldBe(items.Select(item => item.GetProperty("at").GetDateTimeOffset()).OrderDescending());
            list.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(5);
            items.ShouldAllBe(item => !PrivatePrefixes.Any(prefix => item.GetProperty("action").GetString()!.StartsWith(prefix, StringComparison.Ordinal)));
            AdminSupport.ShouldNotExposePeople(list);

            // Who did it, and what.
            items.ShouldAllBe(item => item.GetProperty("actor").GetProperty("userId").GetGuid() == world.User.UserId
                                      && item.GetProperty("actor").GetProperty("displayName").GetString() == "Ann");

            var parameters = items[0].GetProperty("details").GetProperty("changes").EnumerateArray().Single();
            parameters.GetProperty("key").GetString().ShouldBe("nMin");
            parameters.GetProperty("from").GetInt32().ShouldBe(20);
            parameters.GetProperty("to").GetInt32().ShouldBe(5);

            var complexity = items[1].GetProperty("details");
            complexity.GetProperty("before").GetProperty("source").GetString().ShouldBe("auto");
            complexity.GetProperty("after").GetProperty("source").GetString().ShouldBe("manual");
            complexity.GetProperty("after").GetProperty("ruleCount").GetInt32().ShouldBe(2);
            // jsonb does not keep the order of the keys; the point is that nothing but the two summaries is there (no rules).
            complexity.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ShouldBe(["after", "before"]);

            items[2].GetProperty("targetType").GetString().ShouldBe("user");
            items[2].GetProperty("targetId").GetString().ShouldBe(dev.UserId.ToString());
            items[2].GetProperty("details").GetProperty("role").GetString().ShouldBe("developer");
            items[4].GetProperty("details").GetProperty("externalKey").GetString().ShouldBe("SMALL");
        }

        // No address, no rule of the complexity mapping, no text of the forecast anywhere in the body.
        listBody.ShouldNotContain(dev.Email, Case.Insensitive);
        listBody.ShouldNotContain(world.User.Email, Case.Insensitive);
        listBody.ShouldNotContain("\"level\"");
        listBody.ShouldNotContain("Export reports to Excel");
        listBody.ShouldNotContain("one-off");

        // Filters and paging.
        using (var members = await world.GetJsonAsync("/audit?action=member.added"))
        {
            members.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(1);
        }

        using (var page = await world.GetJsonAsync("/audit?pageSize=2&page=2"))
        {
            page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString()).ShouldBe(["member.added", "sync.requested"]);
            page.RootElement.GetProperty("page").GetInt32().ShouldBe(2);
            page.RootElement.GetProperty("pageSize").GetInt32().ShouldBe(2);
            page.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(5);
        }

        string memberAddedAt;
        using (var members = await world.GetJsonAsync("/audit?action=member.added"))
        {
            memberAddedAt = members.RootElement.GetProperty("items")[0].GetProperty("at").GetString()!;
        }

        // From is inclusive and to is exclusive.
        using (var from = await world.GetJsonAsync($"/audit?from={Uri.EscapeDataString(memberAddedAt)}"))
        {
            from.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString())
                .ShouldBe(["parameters.changed", "complexity_mapping.changed", "member.added"]);
        }

        using (var to = await world.GetJsonAsync($"/audit?to={Uri.EscapeDataString(memberAddedAt)}"))
        {
            to.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString())
                .ShouldBe(["sync.requested", "project.created"]);
        }

        // An action that is not in the journal is refused, whether it exists (a forecast) or not.
        await (await world.SendAsync(HttpMethod.Get, "/audit?action=prediction.created")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "action", "invalid");
        await (await world.SendAsync(HttpMethod.Get, "/audit?action=tracker_link.confirmed")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "action", "invalid");
        await (await world.SendAsync(HttpMethod.Get, "/audit?action=nonsense")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "action", "invalid");
        await (await world.SendAsync(HttpMethod.Get, "/audit?pageSize=101")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "pageSize", "out_of_range");

        // Who may read it: team leads of this project only.
        await (await world.SendAsync(HttpMethod.Get, "/audit", null, dev.AccessToken)).AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        await (await other.SendAsync(HttpMethod.Get, "/audit", null, world.Token)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await world.SendAsync(HttpMethod.Get, "/audit", null, other.Token)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");

        // The journal of another project is its own.
        using var otherJournal = await other.GetJsonAsync("/audit");
        otherJournal.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString()).ShouldBe(["project.created"]);
    }

    [DockerFact]
    public async Task Audit_AnEntryOfADeletedUser_HasNoActor()
    {
        var factory = fixture.Factory;
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");
        var dev = await AdminSupport.AddMemberAsync(world, "developer");
        (await world.SendAsync(HttpMethod.Put, $"/members/{dev.UserId}", new { role = "teamLead" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The second team lead makes a change, and then the user is deleted (the log keeps the id, the user is gone).
        (await world.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { k = 7 }, dev.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM identity.asp_net_users WHERE id = {dev.UserId}", Ct);
            return 0;
        });

        using var list = await world.GetJsonAsync("/audit?action=parameters.changed");
        var entry = list.RootElement.GetProperty("items").EnumerateArray().Single();
        entry.GetProperty("actor").ValueKind.ShouldBe(JsonValueKind.Null);
        entry.GetProperty("details").GetProperty("changes").GetArrayLength().ShouldBe(1);
    }
}
