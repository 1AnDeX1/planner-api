using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Forecasting;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>Plan 20 end to end: the switch "I am confident in the task", the final features of an import, their backfill, and the two models.</summary>
[Collection(ForecastTestGroup.Name)]
[Trait("Plan", "20")]
[Trait("UC", "UC-02")]
public class FeatureVariantApiTests
{
    private readonly ForecastFixture _fixture;

    public FeatureVariantApiTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Request(bool? confident, string title = "Export download csv archive dump") => new
    {
        title,
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = 300,
        confidentInTask = confident,
    };

    private async Task<SyncWorld> ImportedAsync(string projectKey)
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, projectKey);
        await world.StartSyncAcceptedAsync("full");
        return world;
    }

    private static async Task<JsonDocument> SendAsync(SyncWorld world, HttpMethod method, string path, object? body, HttpStatusCode expected)
    {
        var response = await SyncWorld.SendAsync(world.Client, method, $"/api/v1/projects/{world.ProjectId}{path}", world.Token, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, text);
        return JsonDocument.Parse(text);
    }

    private static Task<JsonDocument> CreateAsync(SyncWorld world, object body)
        => SendAsync(world, HttpMethod.Post, "/forecasts", body, HttpStatusCode.Created);

    private async Task BumpIndexVersionAsync(Guid projectId)
        => await _fixture.ChangeProjectAsync(projectId, project => project.BumpIndexVersion(DateTimeOffset.UtcNow));

    // Of all issues of the project, or only of those whose key ends in an odd digit up to five.
    private Task<int> DeleteFinalFeaturesAsync(Guid projectId, bool onlyPart = false)
        => _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM planner.issue_features_final f USING planner.issue i
            WHERE i.id = f.issue_id AND i.project_id = {projectId} AND (NOT {onlyPart} OR right(i.external_key, 1) IN ('1', '3', '5'))
            """,
            Ct));

    private Task<(int Eligible, int WithFinal)> CountFinalAsync(Guid projectId)
        => _fixture.QueryAsync(async db =>
        {
            var eligible = db.Issues.AsNoTracking().Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker);
            return (await eligible.CountAsync(Ct), await eligible.CountAsync(i => i.FinalFeatures != null, Ct));
        });

    [DockerFact]
    public async Task TheSwitch_IsStored_ShownAndKeptByARecalculation()
    {
        var world = await ImportedAsync("DEMO");

        using var byDefault = await CreateAsync(world, Request(null));
        using var confident = await CreateAsync(world, Request(true));

        byDefault.RootElement.GetProperty("confidentInTask").GetBoolean().ShouldBeFalse();
        confident.RootElement.GetProperty("confidentInTask").GetBoolean().ShouldBeTrue();

        var ids = new[] { byDefault.RootElement.GetProperty("id").GetGuid(), confident.RootElement.GetProperty("id").GetGuid() };
        var rows = await _fixture.QueryAsync(db => db.Predictions.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(Ct));
        var creationRow = rows.Single(p => p.Id == ids[0]);
        var finalRow = rows.Single(p => p.Id == ids[1]);
        creationRow.FeatureVariant.ShouldBe(FeatureVariant.Creation);
        creationRow.ParamsHash.ShouldBe(creationRow.Parameters.Hash());
        finalRow.FeatureVariant.ShouldBe(FeatureVariant.Final);
        finalRow.ParamsHash.ShouldBe(finalRow.Parameters.Hash(FeatureVariant.Final));
        finalRow.ParamsHash.ShouldNotBe(creationRow.ParamsHash);
        (await _fixture.QueryAsync(db => db.Database
            .SqlQuery<string>($"SELECT feature_variant AS \"Value\" FROM planner.prediction WHERE id = {ids[1]}").SingleAsync(Ct))).ShouldBe("final");

        using var read = await SendAsync(world, HttpMethod.Get, $"/forecasts/{ids[1]}", null, HttpStatusCode.OK);
        read.RootElement.GetProperty("confidentInTask").GetBoolean().ShouldBeTrue();

        // The body of a recalculation has no such field, and one that is sent anyway changes nothing.
        using var recalculated = await SendAsync(
            world, HttpMethod.Post, $"/forecasts/{ids[1]}/recalculate", new { userEstimateMinutes = 120, confidentInTask = false }, HttpStatusCode.OK);
        recalculated.RootElement.GetProperty("confidentInTask").GetBoolean().ShouldBeTrue();
        recalculated.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
        recalculated.RootElement.GetProperty("p50Minutes").GetInt32().ShouldBe(confident.RootElement.GetProperty("p50Minutes").GetInt32());
        var after = await _fixture.QueryAsync(db => db.Predictions.AsNoTracking().SingleAsync(p => p.Id == ids[1], Ct));
        after.FeatureVariant.ShouldBe(FeatureVariant.Final);
        after.ParamsHash.ShouldBe(finalRow.ParamsHash);
    }

    [DockerFact]
    public async Task AnImportOfAnUpdatedIssue_RebuildsTheFinalFeatures_AndLeavesThoseAtCreation()
    {
        try
        {
            var world = await ImportedAsync("DEMO");
            var before = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
                .Where(i => i.ProjectId == world.ProjectId && i.IsEligible && i.IssueType == "Story")
                .OrderBy(i => i.ExternalKey)
                .Take(40)
                .ToListAsync(Ct));
            before.Count.ShouldBe(40);

            // Only the current fields change; what the issues were at creation stays what it was.
            var updatedAt = DateTimeOffset.UtcNow;
            foreach (var issue in before)
            {
                _fixture.Factory.Source.Replace("DEMO", issue.ExternalKey, tracked => tracked with
                {
                    Summary = "quokka zeppelin " + tracked.Summary,
                    Components = ["quokka"],
                    Labels = ["quokka"],
                    UpdatedAt = updatedAt,
                });
            }

            await world.StartSyncAcceptedAsync("incremental");

            var ids = before.Select(i => i.Id).ToList();
            var after = await _fixture.QueryAsync(db => db.Issues.AsNoTracking().Where(i => ids.Contains(i.Id)).ToListAsync(Ct));
            foreach (var issue in after)
            {
                var old = before.Single(i => i.Id == issue.Id);
                issue.FinalFeatures!.Summary.ShouldBe("quokka zeppelin " + old.FinalFeatures!.Summary);
                issue.FinalFeatures.Components.ShouldBe(["quokka"]);
                issue.FinalFeatures.Tokens.ShouldContain("quokka");
                issue.Features!.Summary.ShouldBe(old.Features!.Summary);
                issue.Features.Components.ShouldBe(old.Features.Components);
                issue.Features.Tokens.ShouldBe(old.Features.Tokens);
            }

            // The two variants now give different forecasts for the same new issue: other texts, other clusters, other samples.
            var title = "quokka zeppelin export download";
            var quokka = new[] { "quokka" };
            using var creation = await CreateAsync(world, new { title, issueType = "story", components = quokka, labels = quokka, confidentInTask = false });
            using var final = await CreateAsync(world, new { title, issueType = "story", components = quokka, labels = quokka, confidentInTask = true });

            var changed = before.Select(i => i.ExternalKey).ToHashSet(StringComparer.Ordinal);
            var finalAnalogs = Shown(final.RootElement);
            finalAnalogs.ShouldNotBeEmpty();
            changed.ShouldContain(finalAnalogs[0], "the nearest analog of the final variant is an issue that now speaks of the new subject");
            Shown(creation.RootElement).ShouldNotBe(finalAnalogs);

            // The names of the analogs are those of the issues now, in both variants.
            if (creation.RootElement.GetProperty("analogs").GetArrayLength() > 0)
            {
                var names = after.ToDictionary(i => i.ExternalKey, i => i.Summary, StringComparer.Ordinal);
                foreach (var analog in creation.RootElement.GetProperty("analogs").EnumerateArray())
                {
                    if (names.TryGetValue(analog.GetProperty("key").GetString()!, out var summary))
                    {
                        analog.GetProperty("title").GetString().ShouldBe(summary);
                    }
                }
            }
        }
        finally
        {
            _fixture.Factory.ResetScenario();
        }

        static List<string> Shown(JsonElement root)
        {
            var list = root.GetProperty("status").GetString() == "ok" ? root.GetProperty("analogs") : root.GetProperty("abstain").GetProperty("nearest");
            return [.. list.EnumerateArray().Select(analog => analog.GetProperty("key").GetString()!)];
        }
    }

    [DockerFact]
    public async Task AProjectWhoseIssuesHaveNoFinalFeatures_GetsTheSameForecastAsAfterARecomputation()
    {
        var world = await ImportedAsync("DEMO");
        var (eligible, _) = await CountFinalAsync(world.ProjectId);

        // As a database written before plan 20 and then recomputed.
        await DeleteFinalFeaturesAsync(world.ProjectId);
        await world.StartSyncAcceptedAsync("recompute");
        (await CountFinalAsync(world.ProjectId)).ShouldBe((eligible, eligible), "a recomputation builds every final feature that is missing");
        await BumpIndexVersionAsync(world.ProjectId);
        using var recomputed = await CreateAsync(world, Request(true));
        var expected = CreationVariantGoldenTests.Describe("x", recomputed.RootElement);

        // Nothing at all, and then only a part: the forecast fills what is missing before the model is built.
        foreach (var onlyPart in new[] { false, true })
        {
            (await DeleteFinalFeaturesAsync(world.ProjectId, onlyPart)).ShouldBeGreaterThan(0);
            await BumpIndexVersionAsync(world.ProjectId);
            (await CountFinalAsync(world.ProjectId)).WithFinal.ShouldBeLessThan(eligible);

            using var forecast = await CreateAsync(world, Request(true));

            CreationVariantGoldenTests.Describe("x", forecast.RootElement).ShouldBe(expected);
            (await CountFinalAsync(world.ProjectId)).ShouldBe((eligible, eligible));
            var history = await _fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>().GetAsync(world.ProjectId, FeatureVariant.Final, Ct);
            history.Issues.Count.ShouldBe(eligible, "never a part of the history");
        }
    }

    [DockerFact]
    public async Task AForecastWithoutTheSwitch_NeedsNoFinalFeatures()
    {
        var world = await ImportedAsync("SMALL");
        await DeleteFinalFeaturesAsync(world.ProjectId);
        await BumpIndexVersionAsync(world.ProjectId);

        using var forecast = await CreateAsync(world, Request(false));

        (await CountFinalAsync(world.ProjectId)).WithFinal.ShouldBe(0, "the default variant does not read or write the final features");
    }

    [DockerFact]
    public async Task TheHistoryAndTheModel_AreCachedPerVariant()
    {
        var world = await ImportedAsync("SMALL");
        var histories = _fixture.Factory.Services.GetRequiredService<CachedHistoryProvider>();
        var models = _fixture.Factory.Services.GetRequiredService<CachedForecastModelProvider>();
        var parameters = ForecastParameters.Default;
        var later = DateTimeOffset.UtcNow.AddDays(1);

        var creation = await histories.GetAsync(world.ProjectId, FeatureVariant.Creation, Ct);
        var final = await histories.GetAsync(world.ProjectId, FeatureVariant.Final, Ct);
        var loads = histories.LoadCount;

        final.ShouldNotBeSameAs(creation);
        creation.Variant.ShouldBe(FeatureVariant.Creation);
        final.Variant.ShouldBe(FeatureVariant.Final);
        final.IndexVersion.ShouldBe(creation.IndexVersion, "one index version serves both variants");
        (await histories.GetAsync(world.ProjectId, FeatureVariant.Final, Ct)).ShouldBeSameAs(final);
        (await histories.GetAsync(world.ProjectId, Ct)).ShouldBeSameAs(creation);
        histories.LoadCount.ShouldBe(loads);

        var built = models.BuildCount;
        var creationModel = await models.GetAsync(creation, parameters, TextMode.Words, later, Ct);
        var finalModel = await models.GetAsync(final, parameters, TextMode.Words, later, Ct);
        finalModel.ShouldNotBeSameAs(creationModel);
        (await models.GetAsync(creation, parameters, TextMode.Words, later, Ct)).ShouldBeSameAs(creationModel);
        (await models.GetAsync(final, parameters, TextMode.Words, later, Ct)).ShouldBeSameAs(finalModel);
        models.BuildCount.ShouldBe(built + 2);
    }

    [DockerFact]
    public async Task TheBackgroundBuild_MakesTheModelsOfBothVariants()
    {
        var world = await ImportedAsync("SMALL");
        await DeleteFinalFeaturesAsync(world.ProjectId);
        await BumpIndexVersionAsync(world.ProjectId);
        var models = _fixture.Factory.Services.GetRequiredService<CachedForecastModelProvider>();
        var built = models.BuildCount;

        await using (var scope = _fixture.Factory.Services.CreateAsyncScope())
        {
            await ActivatorUtilities.CreateInstance<BuildForecastModelJob>(scope.ServiceProvider).RunAsync(world.ProjectId, Ct);
        }

        models.BuildCount.ShouldBe(built + 2);
        var (eligible, withFinal) = await CountFinalAsync(world.ProjectId);
        withFinal.ShouldBe(eligible);
        using var creation = await CreateAsync(world, Request(false));
        using var final = await CreateAsync(world, Request(true));
        models.BuildCount.ShouldBe(built + 2, "both forecasts found their model ready");
    }
}
