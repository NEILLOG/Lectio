namespace Lectio.Rag.Abstractions;

/// <summary>
/// Represents an individual candidate document chunk passed to <see cref="IReranker"/> for cross-encoder scoring.
/// </summary>
public sealed record RerankCandidate
{
    /// <summary>
    /// Unique identifier of the candidate (typically matching <see cref="LectioVectorRecord.Id"/>).
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Candidate text content evaluated against the search query.
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// Optional initial recall score produced by the first-stage retriever (e.g. vector similarity).
    /// </summary>
    public double? InitialScore { get; init; }

    /// <summary>
    /// Optional metadata pairs associated with the candidate.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}
