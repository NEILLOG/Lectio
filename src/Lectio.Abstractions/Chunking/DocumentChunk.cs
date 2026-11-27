namespace Lectio.Abstractions;

/// <summary>
/// Represents a RAG-ready text chunk emitted by <see cref="IDocumentChunker"/>.
/// </summary>
public sealed record DocumentChunk
{
    /// <summary>
    /// Zero-based sequential index of the chunk within the document.
    /// </summary>
    public required int Index { get; init; }

    /// <summary>
    /// Final clean text content (including <see cref="ContextHeader"/> when enabled) ready for embedding.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Optional human-readable breadcrumb header (e.g. <c>[報告.xlsx &gt; 營收表]</c>).
    /// </summary>
    public string? ContextHeader { get; init; }

    /// <summary>
    /// Estimated token count of <see cref="Content"/> computed via <see cref="ITokenCounter"/>.
    /// </summary>
    public required int EstimatedTokens { get; init; }

    /// <summary>
    /// Source location metadata used for citations and retrieval filtering.
    /// </summary>
    public required ChunkSourceMetadata Source { get; init; }
}
