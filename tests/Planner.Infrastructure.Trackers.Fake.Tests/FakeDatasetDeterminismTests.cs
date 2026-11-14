using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The dataset is the same on every run and every machine. The fingerprints below pin it: a change of the generator
/// (a different draw, template or constant) changes them and must be accepted on purpose, together with docs/fake-dataset.md.
/// </summary>
public class FakeDatasetDeterminismTests
{
    // To update after a deliberate change of the generator: run this test class, copy the actual values from the failure message.
    private const string DemoFingerprint = "76ED1FA6BF35C82D16F5D1D804474DDFB54FF1508525F05A560A2AC0F489EB06";
    private const string SmallFingerprint = "5A7684EF06315BCFE43B692DB47D8983C11503B20187640FCBD58FD51CDA32E8";

    [Fact]
    public void Generate_TwiceInOneProcess_GivesIdenticalDatasets()
    {
        var first = FakeDataset.Generate();
        var second = FakeDataset.Generate();

        foreach (var key in new[] { "DEMO", "SMALL" })
        {
            DatasetFingerprint.Of(first, key).ShouldBe(DatasetFingerprint.Of(second, key), key);
        }
    }

    [Fact]
    public void Standard_IsTheSameAsAFreshGeneration()
    {
        var fresh = FakeDataset.Generate();

        foreach (var key in new[] { "DEMO", "SMALL" })
        {
            DatasetFingerprint.Of(DatasetAccess.Dataset, key).ShouldBe(DatasetFingerprint.Of(fresh, key), key);
        }
    }

    [Fact]
    public void Standard_IsGeneratedOnceAndShared()
        => ReferenceEquals(StandardFakeDataSource.Dataset, StandardFakeDataSource.Dataset).ShouldBeTrue();

    [Fact]
    public void Standard_UnderConcurrentFirstUse_IsStillOneInstance()
    {
        var seen = Enumerable.Range(0, 8).AsParallel().Select(_ => StandardFakeDataSource.Dataset).ToArray();

        seen.Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void DemoFingerprint_MatchesTheRecordedOne()
        => DatasetFingerprint.Of(DatasetAccess.Dataset, "DEMO").ShouldBe(DemoFingerprint);

    [Fact]
    public void SmallFingerprint_MatchesTheRecordedOne()
        => DatasetFingerprint.Of(DatasetAccess.Dataset, "SMALL").ShouldBe(SmallFingerprint);

    [Fact]
    public void Projects_UseSeparateStreams_SoTheyDoNotShareTheirNumbers()
    {
        var demo = DatasetAccess.Truth("DEMO").Issues.Take(15).Select(t => (t.Theme, t.Complexity));
        var small = DatasetAccess.Truth("SMALL").Issues.Take(15).Select(t => (t.Theme, t.Complexity));

        demo.ShouldNotBe(small);
    }

    [Fact]
    public void Spec_FixesTheAnchorTheSeedAndTheStreams()
    {
        FakeDatasetSpec.AnchorDate.ShouldBe(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        FakeDatasetSpec.Seed.ShouldBe(42UL);
        FakeDatasetSpec.Projects.Select(project => (project.Key, project.Stream)).ShouldBe([("DEMO", 54UL), ("SMALL", 55UL)]);
    }
}
