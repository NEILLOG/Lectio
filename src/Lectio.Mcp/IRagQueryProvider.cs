namespace Lectio.Mcp;

/// <summary>
/// Abstraction for pluggable RAG retrieval backends exposed through Lectio MCP tools.
/// </summary>
public interface IRagQueryProvider
{
    /// <summary>
    /// Searches indexed knowledge bases for document chunks matching the specified query.
    /// </summary>
    /// <param name="request">Structured search query and filtering parameters.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous search operation.</param>
    /// <returns>The search result containing matching hits.</returns>
    Task<RagSearchResult> SearchAsync(RagSearchRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves full reconstructed detail for a specific page or worksheet of a document.
    /// </summary>
    /// <param name="documentId">Unique identifier of the target document.</param>
    /// <param name="pageOrSheet">One-based page number or worksheet name.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous retrieval operation.</param>
    /// <returns>The section detail when found; otherwise, <see langword="null"/>.</returns>
    Task<DocumentSectionDetail?> GetDocumentSectionAsync(
        string documentId,
        string pageOrSheet,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists available knowledge bases that can be queried.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the asynchronous listing operation.</param>
    /// <returns>Read-only list of available knowledge base descriptors.</returns>
    Task<IReadOnlyList<KnowledgeBaseInfo>> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default);
}
