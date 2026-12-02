namespace Lectio.Rag.Abstractions;

/// <summary>
/// Summary produced upon completion of <see cref="IIngestionPipeline.IngestAsync"/>.
/// </summary>
public sealed record IngestionResult
{
    /// <summary>
    /// Identifier of the ingested document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Optional identifier of the knowledge base into which the document was ingested.
    /// </summary>
    public string? KnowledgeBaseId { get; init; }

    /// <summary>
    /// Number of embedded chunks persisted to the vector store.
    /// </summary>
    public required int ChunkCount { get; init; }

    /// <summary>
    /// Number of full document sections persisted to <see cref="IDocumentStore"/>.
    /// </summary>
    public required int SectionCount { get; init; }

    /// <summary>
    /// Total embedding token count reported by the <see cref="Microsoft.Extensions.AI.IEmbeddingGenerator{TInput, TEmbedding}"/>, when available.
    /// </summary>
    public long? EmbeddingTokensUsed { get; init; }

    /// <summary>
    /// Non-fatal warnings encountered during parsing, vision enrichment, or ingestion.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Total elapsed wall-clock duration of the ingestion operation.
    /// </summary>
    public required TimeSpan Duration { get; init; }
}
