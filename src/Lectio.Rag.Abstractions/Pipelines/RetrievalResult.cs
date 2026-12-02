namespace Lectio.Rag.Abstractions;

/// <summary>
/// Result payload produced by <see cref="IRetrievalPipeline.RetrieveAsync"/>.
/// </summary>
public sealed record RetrievalResult
{
    /// <summary>
    /// Query text that produced this retrieval result.
    /// </summary>
    public required string Query { get; init; }

    /// <summary>
    /// Ordered list of final ranked hits after filtering, optional reranking, and truncation.
    /// </summary>
    public IReadOnlyList<RetrievalHit> Hits { get; init; } = [];

    /// <summary>
    /// Optional number of first-stage vector candidates recalled prior to filtering and top-K truncation.
    /// </summary>
    public int? TotalCandidates { get; init; }

    /// <summary>
    /// Indicates whether <see cref="IReranker"/> was applied during this retrieval call.
    /// </summary>
    public bool Reranked { get; init; }

    /// <summary>
    /// Elapsed wall-clock duration of the retrieval operation.
    /// </summary>
    public TimeSpan Duration { get; init; }
}
