using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// The generated content of the demo tracker: the projects with their issues and, beside them, the "truth" about every issue
/// (what the generator built it to be). Deterministic: <see cref="Generate"/> gives the same data on every run and every machine
/// (own PCG32 generator, fixed seed and anchor date). The issues themselves carry no trace of the truth.
/// </summary>
public sealed class FakeDataset
{
    private FakeDataset(IReadOnlyList<FakeProjectData> projects, IReadOnlyDictionary<string, FakeProjectTruth> truth)
    {
        Projects = projects;
        Truth = truth;
    }

    public IReadOnlyList<FakeProjectData> Projects { get; }

    /// <summary>The truth of each project, by project key.</summary>
    public IReadOnlyDictionary<string, FakeProjectTruth> Truth { get; }

    public static FakeDataset Generate()
    {
        var projects = new List<FakeProjectData>();
        var truth = new Dictionary<string, FakeProjectTruth>(StringComparer.Ordinal);

        foreach (var spec in FakeDatasetSpec.Projects)
        {
            var (issues, rows) = new ProjectGenerator(spec).Generate();
            projects.Add(new FakeProjectData(spec.ExternalId, spec.Key, spec.Name, issues)
            {
                Backlog = BacklogGenerator.Generate(spec.Key, issues),
            });
            truth.Add(spec.Key, new FakeProjectTruth(rows));
        }

        return new FakeDataset(projects, truth);
    }
}
