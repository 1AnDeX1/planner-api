using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Issues;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary><c>getForecastInputOptions</c>: the values of the forecast form, with the types that can be forecast marked.</summary>
[Trait("UC", "UC-02")]
public class ForecastInputOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedFacets : IFacetsQueries
    {
        private readonly FacetsDto _facets;

        public FixedFacets(FacetsDto facets) => _facets = facets;

        public Task<FacetsDto> GetAsync(Guid projectId, int maxLabels, CancellationToken ct) => Task.FromResult(_facets);

        public Task<IReadOnlyList<FacetValueDto>> GetTypesAsync(Guid projectId, CancellationToken ct) => Task.FromResult(_facets.IssueTypes);
    }

    private static FacetValueDto[] Values(int count) => [.. Enumerable.Range(0, count).Select(i => new FacetValueDto("v" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), 1000 - i))];

    [Fact]
    public async Task Types_AreForecastable_FromNMinOfTheProject()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection()); // nMin 5 by default
        var facets = new FacetsDto([new("story", 20), new("bug", 5), new("task", 4), new("epic", 0)], [], []);

        var result = await new GetForecastInputOptionsHandler(world.Access, world.ProjectQueries, new FixedFacets(facets))
            .HandleAsync(new GetForecastInputOptionsQuery(project.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Types.Select(t => (t.Name, t.EligibleCount, t.Forecastable)).ShouldBe(
            [("story", 20, true), ("bug", 5, true), ("task", 4, false), ("epic", 0, false)]);
    }

    [Fact]
    public async Task ComponentsAndLabels_AreCappedAtAHundred_AndTypesAreNot()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var facets = new FacetsDto([.. Values(150)], [.. Values(150)], [.. Values(150)]);

        var result = await new GetForecastInputOptionsHandler(world.Access, world.ProjectQueries, new FixedFacets(facets))
            .HandleAsync(new GetForecastInputOptionsQuery(project.Id), Ct);

        result.Value.Types.Count.ShouldBe(150, "every type is returned");
        result.Value.Components.Count.ShouldBe(100);
        result.Value.Labels.Count.ShouldBe(100);
        result.Value.Components[0].ShouldBe(new ForecastInputValueDto("v000", 1000), "the order of the query is kept");
    }

    [Fact]
    public async Task AStranger_GetsNotFound_AndNothingIsRead()
    {
        var world = new TrackerWorld();
        var other = world.AddProject(world.AddConnection(), author: Guid.NewGuid());
        var stranger = new TrackerWorld();

        var result = await new GetForecastInputOptionsHandler(stranger.Access, stranger.ProjectQueries, new FixedFacets(new FacetsDto([], [], [])))
            .HandleAsync(new GetForecastInputOptionsQuery(other.Id), Ct);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("project.not_found");
    }
}
