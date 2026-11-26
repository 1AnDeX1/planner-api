namespace Planner.Application.Abstractions.Forecasting;

/// <summary>One task whose concepts are wanted. The title and the description leave the system (docs/privacy.md).</summary>
public sealed record ConceptSource(string Id, string Title, string? Description);

/// <summary>Why concepts could not be extracted.</summary>
public enum ConceptFailure
{
    /// <summary>No API key is configured.</summary>
    NoKey,

    /// <summary>The service did not answer in time, refused, or answered with an error (after the retries).</summary>
    Unavailable,

    /// <summary>The service answered, but not with something that can be used.</summary>
    InvalidResponse,
}

/// <summary>
/// The result of one call: the normalized concepts of every task that got an answer (by <see cref="ConceptSource.Id"/>), or the failure.
/// A task the model skipped is simply absent from <see cref="Concepts"/>.
/// </summary>
public sealed record ConceptExtraction(IReadOnlyDictionary<string, IReadOnlyList<string>> Concepts, ConceptFailure? Failure)
{
    public static ConceptExtraction Failed(ConceptFailure failure) => new(new Dictionary<string, IReadOnlyList<string>>(), failure);
}

/// <summary>
/// Extracts up to eight normalized concepts from each task (plan 14, stage C). A port: the implementation talks to a third-party service,
/// so it never logs the text, the answer or the key.
/// </summary>
public interface ITextConceptExtractor
{
    /// <summary>Whether a key is configured; without one the mode <c>claude</c> is not available.</summary>
    bool IsConfigured { get; }

    /// <summary>The version of the prompt and of the normalization; concepts of another version are extracted again.</summary>
    string Version { get; }

    /// <summary>Asks for the concepts of the tasks (one request for a small batch). Never throws for a failure of the service.</summary>
    Task<ConceptExtraction> ExtractAsync(IReadOnlyList<ConceptSource> tasks, CancellationToken ct);
}
