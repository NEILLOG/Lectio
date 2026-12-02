namespace Lectio.Rag.Abstractions;

/// <summary>
/// Represents a single scored candidate returned by <see cref="IReranker.RerankAsync"/>.
/// </summary>
public sealed record RerankResult
{
    /// <summary>
    /// Identifier matching the input <see cref="RerankCandidate.Id"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Zero-based index of the candidate in the original input list passed to <see cref="IReranker.RerankAsync"/>.
    /// </summary>
    public required int OriginalIndex { get; init; }

    /// <summary>
    /// Relevance score assigned by the reranker model (higher indicates stronger relevance).
    /// </summary>
    public required double Score { get; init; }
}
