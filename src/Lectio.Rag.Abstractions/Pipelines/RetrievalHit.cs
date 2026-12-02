using Lectio.Abstractions;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Represents a single ranked document chunk returned by <see cref="IRetrievalPipeline.RetrieveAsync"/>.
/// </summary>
public sealed record RetrievalHit
{
    /// <summary>
    /// Unique identifier of the chunk record (typically <c>{DocumentId}:{ChunkIndex}</c>).
    /// </summary>
    public required string ChunkId { get; init; }

    /// <summary>
    /// Unique identifier of the source document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Optional identifier of the knowledge base containing the source document.
    /// </summary>
    public string? KnowledgeBaseId { get; init; }

    /// <summary>
    /// Original file name of the source document.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Retrieved chunk text content.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Optional human-readable breadcrumb context header associated with the chunk.
    /// </summary>
    public string? ContextHeader { get; init; }

    /// <summary>
    /// Similarity score reported by the first-stage vector search.
    /// </summary>
    public required double VectorScore { get; init; }

    /// <summary>
    /// Semantic relevance score assigned by <see cref="IReranker"/>, when reranking was applied.
    /// </summary>
    public double? RerankScore { get; init; }

    /// <summary>
    /// Effective ranking score used to order and filter results (equals <see cref="RerankScore"/> when reranked, otherwise <see cref="VectorScore"/>).
    /// </summary>
    public required double FinalScore { get; init; }

    /// <summary>
    /// Structured provenance metadata linking this hit back to its source page, slide, worksheet, and headings.
    /// </summary>
    public required ChunkSourceMetadata Source { get; init; }

    /// <summary>
    /// Optional custom metadata pairs deserialized from the vector record.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}
