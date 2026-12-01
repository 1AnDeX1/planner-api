namespace Planner.Application.Abstractions.Persistence;

public sealed record EligibilityCounts(int Eligible, int Ineligible);

/// <summary>The versions a project has in the database right now (not the ones a loaded aggregate remembers).</summary>
public sealed record ProjectVersions(int ComplexityMappingVersion);

/// <summary>What the import needs to know about the stored issues of a project, without loading them.</summary>
public interface IImportQueries
{
    /// <summary>The tracker ids of every stored issue of the project (deleted ones included).</summary>
    Task<IReadOnlyList<string>> ListStoredExternalIdsAsync(Guid projectId, CancellationToken ct);

    /// <summary>Issues whose complexity was computed with another <c>complexity_mapping_version</c> than the given one.</summary>
    Task<IReadOnlyList<Guid>> ListStaleIssueIdsAsync(Guid projectId, int complexityMappingVersion, int take, CancellationToken ct);

    Task<int> CountStaleAsync(Guid projectId, int complexityMappingVersion, CancellationToken ct);

    /// <summary>Read fresh from the database. A run that has been going for a while uses it to see whether the complexity mapping changed under its feet.</summary>
    Task<ProjectVersions> GetVersionsAsync(Guid projectId, CancellationToken ct);

    /// <summary>The story points of the snapshots of the completed issues that have them; the input of the first complexity mapping.</summary>
    Task<IReadOnlyList<decimal>> ListStoryPointsForComplexityAsync(Guid projectId, CancellationToken ct);

    /// <summary>
    /// Usable issues (eligible, not deleted in the tracker) that have no final features of <paramref name="featureVersion"/> (plan 20):
    /// those of a database written before plan 20, or built by an older algorithm.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListIssuesWithoutFinalFeaturesAsync(Guid projectId, int featureVersion, int take, CancellationToken ct);

    /// <summary>Eligible and not eligible issues among the stored ones that are not deleted in the tracker.</summary>
    Task<EligibilityCounts> CountEligibilityAsync(Guid projectId, CancellationToken ct);
}
