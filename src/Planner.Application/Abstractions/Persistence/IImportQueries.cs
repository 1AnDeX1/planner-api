namespace Planner.Application.Abstractions.Persistence;

public sealed record EligibilityCounts(int Eligible, int Ineligible);

/// <summary>The versions a project has in the database right now (not the ones a loaded aggregate remembers).</summary>
public sealed record ProjectVersions(int MappingVersion, int ComplexityMappingVersion);

/// <summary>What the import needs to know about the stored issues of a project, without loading them.</summary>
public interface IImportQueries
{
    /// <summary>The tracker ids of every stored issue of the project (deleted ones included).</summary>
    Task<IReadOnlyList<string>> ListStoredExternalIdsAsync(Guid projectId, CancellationToken ct);

    /// <summary>
    /// Issues whose active time was computed with another <c>mapping_version</c>, or whose complexity with another
    /// <c>complexity_mapping_version</c>, than the given ones.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListStaleIssueIdsAsync(Guid projectId, int mappingVersion, int complexityMappingVersion, int take, CancellationToken ct);

    Task<int> CountStaleAsync(Guid projectId, int mappingVersion, int complexityMappingVersion, CancellationToken ct);

    /// <summary>
    /// Read fresh from the database. A run that has been going for a while uses it to see whether roles, calendar or complexity
    /// mapping were changed under its feet.
    /// </summary>
    Task<ProjectVersions> GetVersionsAsync(Guid projectId, CancellationToken ct);

    /// <summary>The story points (at the start of work) of the completed issues that have them; the input of the first complexity mapping.</summary>
    Task<IReadOnlyList<decimal>> ListStoryPointsForComplexityAsync(Guid projectId, CancellationToken ct);

    /// <summary>Eligible and not eligible issues among the stored ones that are not deleted in the tracker.</summary>
    Task<EligibilityCounts> CountEligibilityAsync(Guid projectId, CancellationToken ct);
}
