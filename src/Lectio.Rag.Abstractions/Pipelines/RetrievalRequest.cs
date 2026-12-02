namespace Lectio.Rag.Abstractions;

/// <summary>
/// Query parameters for executing semantic vector retrieval and optional reranking via <see cref="IRetrievalPipeline"/>.
/// </summary>
public sealed record RetrievalRequest
{
    /// <summary>
    /// Natural language search query.
    /// </summary>
    public required string Query { get; init; }

    /// <summary>
    /// Optional knowledge base identifier restricting retrieved chunks to a single knowledge base.
    /// </summary>
    public string? KnowledgeBaseId { get; init; }

    /// <summary>
    /// Optional vector collection name overriding the pipeline's configured default collection.
    /// </summary>
    public string? CollectionName { get; init; }

    /// <summary>
    /// Maximum number of final hits to return after filtering and optional reranking. Defaults to <c>5</c>.
    /// </summary>
    public int TopK { get; init; } = 5;

    /// <summary>
    /// Optional candidate count recalled from the vector store before reranking;
    /// when <see langword="null"/>, implementations may expand recall automatically when reranking is active.
    /// </summary>
    public int? RecallTopK { get; init; }

    /// <summary>
    /// Optional minimum <see cref="RetrievalHit.FinalScore"/> threshold for returned hits.
    /// </summary>
    public double? MinScore { get; init; }

    /// <summary>
    /// Indicates whether an available <see cref="IReranker"/> should rerank recalled candidates.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnableRerank { get; init; } = true;

    /// <summary>
    /// Optional equality metadata filter pairs (e.g. <c>DocumentId</c>, <c>FileName</c>, or custom metadata keys).
    /// </summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
}
