using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Text;
using static Planner.Domain.UnitTests.Builders.IssueBuilder;

namespace Planner.Domain.UnitTests.Issues;

/// <summary>Plan 20: the two variants of the features of an issue, the hash of a forecast, and the models they make.</summary>
[Trait("Plan", "20")]
[Trait("UC", "UC-02")]
public class FeatureVariantTests
{
    private static IssueFeatures Creation(Issue issue, string summary, string description = "")
    {
        var features = IssueFeaturesBuilder.Build(
            new CreationSnapshot("Story", ["Old"], ["raw"], summary, description),
            new StoryPointsAtCreation(null, StoryPointsOrigin.None),
            ComplexityMapping.Create(ComplexitySource.Manual, Now, [new ComplexityRule(0, 100m, 1)]),
            1,
            Now);
        issue.ReplaceFeatures(features);
        return issue.Features!;
    }

    [Fact]
    public void Create_BuildsTheFinalFeaturesFromTheCurrentFields()
    {
        var issue = NewIssue(State() with
        {
            IssueType = " Task ",
            Summary = "Export invoices to Excel",
            Description = "Monthly totals",
            Components = ["Billing", " api ", "billing"],
            Labels = ["Excel", "excel"],
        });

        var final = issue.FinalFeatures.ShouldNotBeNull();
        final.IssueType.ShouldBe("task");
        final.Components.ShouldBe(["api", "billing"]);
        final.Labels.ShouldBe(["excel"]);
        final.Summary.ShouldBe("Export invoices to Excel");
        final.Description.ShouldBe("Monthly totals");
        final.Tokens.ShouldBe(Tokenizer.Tokenize("Export invoices to Excel", "Monthly totals"));
        final.FeatureVersion.ShouldBe(IssueFeatures.CurrentVersion);
        final.StoryPoints.ShouldBeNull();
        final.Complexity.ShouldBeNull();
        final.BuiltAt.ShouldBe(Now);
        issue.HasCurrentFinalFeatures.ShouldBeTrue();
        issue.Features.ShouldBeNull("the snapshot at creation is built by the import, not by the aggregate");
    }

    [Fact]
    public void UpdateCurrentState_RebuildsTheFinalFeatures_AndLeavesTheSnapshotAtCreationAlone()
    {
        var issue = NewIssue(State() with { Summary = "Raw idea", Description = "" });
        var creation = Creation(issue, "Raw idea");

        issue.UpdateCurrentState(State() with { Summary = "Export invoices", Description = "As agreed", IssueType = "Bug", Components = ["billing"] }, EligibilitySettings.Default, Now.AddDays(1));

        issue.Features.ShouldBeSameAs(creation);
        issue.Features!.Summary.ShouldBe("Raw idea");
        issue.FinalFeatures!.Summary.ShouldBe("Export invoices");
        issue.FinalFeatures.Description.ShouldBe("As agreed");
        issue.FinalFeatures.IssueType.ShouldBe("bug");
        issue.FinalFeatures.Components.ShouldBe(["billing"]);
        issue.FinalFeatures.BuiltAt.ShouldBe(Now.AddDays(1));
    }

    [Fact]
    public void ReplaceFeatures_DoesNotTouchTheFinalFeatures()
    {
        var issue = NewIssue(State() with { Summary = "Final text" });
        var final = issue.FinalFeatures;

        Creation(issue, "Raw text");

        issue.FinalFeatures.ShouldBeSameAs(final);
    }

    [Fact]
    public void RebuildFinalFeatures_GivesTheSameFeaturesAsTheImport()
    {
        var issue = NewIssue(State() with { Summary = "Export invoices", Labels = ["b", "A"] });
        var built = issue.FinalFeatures!;

        issue.RebuildFinalFeatures(Now.AddDays(3));

        var again = issue.FinalFeatures!;
        again.ShouldNotBeSameAs(built);
        again.Tokens.ShouldBe(built.Tokens);
        again.Labels.ShouldBe(built.Labels);
        again.Components.ShouldBe(built.Components);
        again.IssueType.ShouldBe(built.IssueType);
    }

    // ---- the hash of a forecast --------------------------------------------------------------------------------------------

    [Fact]
    public void Hash_OfTheCreationVariant_IsTheHashOfBeforePlan20()
    {
        var parameters = ForecastParameters.Default;

        parameters.CanonicalJson(FeatureVariant.Creation).ShouldBe(parameters.CanonicalJson());
        parameters.CanonicalJson().ShouldNotContain("featureVariant");
        parameters.Hash(FeatureVariant.Creation).ShouldBe(parameters.Hash());
    }

    [Fact]
    public void Hash_DependsOnTheVariant()
    {
        var parameters = ForecastParameters.Default;

        parameters.CanonicalJson(FeatureVariant.Final).ShouldEndWith(",\"featureVariant\":\"final\"}");
        parameters.Hash(FeatureVariant.Final).ShouldNotBe(parameters.Hash(FeatureVariant.Creation));
        parameters.Hash(FeatureVariant.Final).ShouldBe(ForecastParameters.Default.Hash(FeatureVariant.Final));
    }

    // ---- the two models ------------------------------------------------------------------------------------------------

    private static readonly string[] AlphaTopic = ["alpha", "report"];
    private static readonly string[] BetaTopic = ["beta", "login"];
    private static readonly string[] GammaTopic = ["gamma", "invoice"];
    private static readonly string[] DeltaTopic = ["delta", "search"];

    // Twelve issues of one type. At creation the text splits them by "alpha"/"beta" (odd and even); as they are now the text splits them by
    // "first"/"second" half: the same issues, other clusters.
    private static HistorySnapshot History(FeatureVariant variant)
    {
        var issues = Enumerable.Range(0, 12).Select(i =>
        {
            var topic = variant == FeatureVariant.Creation
                ? i % 2 == 0 ? AlphaTopic : BetaTopic
                : i < 6 ? GammaTopic : DeltaTopic;
            return new HistoricalIssue(
                new Guid(i + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
                $"P-{i + 1:00}",
                "story",
                new HashSet<string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal),
                topic,
                null,
                Now.AddDays(-(i + 1)),
                100 + (i * 100),
                null);
        });

        return new HistorySnapshot(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, [.. issues], variant);
    }

    [Fact]
    public void TheVariants_GiveOtherClustersAndOtherSamples()
    {
        var parameters = ForecastParameters.Default with { NCl = 4, NMin = 3, WMax = 1000, EpsBorder = 0 };
        var creation = ClusterModelBuilder.Build(History(FeatureVariant.Creation), parameters, Now, TextMode.Words, cancellationToken: TestContext.Current.CancellationToken);
        var final = ClusterModelBuilder.Build(History(FeatureVariant.Final), parameters, Now, TextMode.Words, cancellationToken: TestContext.Current.CancellationToken);

        static string[] Clusters(ClusterModel model) => [.. model.Types["story"].Clusters
            .Select(cluster => string.Join(',', cluster.Members.Select(index => model.Types["story"].Issues[index].Issue.Key).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)];

        Clusters(creation).ShouldBe(["P-01,P-03,P-05,P-07,P-09,P-11", "P-02,P-04,P-06,P-08,P-10,P-12"]);
        Clusters(final).ShouldBe(["P-01,P-02,P-03,P-04,P-05,P-06", "P-07,P-08,P-09,P-10,P-11,P-12"]);

        var engine = new ClusterForecastEngine();
        var request = new ForecastRequest("story", new HashSet<string>(), new HashSet<string>(), ["alpha", "gamma"], null, null, Now, new HashSet<Guid>(), new HashSet<Guid>());
        var fromCreation = engine.Run(request, creation, parameters);
        var fromFinal = engine.Run(request, final, parameters);

        fromCreation.Status.ShouldBe(ForecastStatus.Ok);
        fromFinal.Status.ShouldBe(ForecastStatus.Ok);
        fromCreation.Analogs.Select(analog => analog.IssueId).Order().SequenceEqual(fromFinal.Analogs.Select(analog => analog.IssueId).Order()).ShouldBeFalse("the samples differ");
        fromCreation.P50Minutes.ShouldNotBe(fromFinal.P50Minutes);
    }
}
