namespace Lectio.Rag.Abstractions;

/// <summary>
/// ORM-agnostic persistence contract for document metadata, full reconstructed sections,
/// knowledge base summaries, and tracked vector chunk identifiers.
/// </summary>
public interface IDocumentStore
{
    /// <summary>
    /// Inserts or replaces a document record along with its sections and associated vector chunk identifiers.
    /// </summary>
    /// <param name="document">Document-level metadata record to persist.</param>
    /// <param name="sections">Ordered full-content sections belonging to the document.</param>
    /// <param name="chunkIds">Ordered vector record keys associated with the document for later cleanup.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous write operation.</param>
    /// <returns>A task representing the asynchronous upsert operation.</returns>
    Task UpsertDocumentAsync(
        StoredDocumentRecord document,
        IReadOnlyList<StoredSectionRecord> sections,
        IReadOnlyList<string> chunkIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the stored document metadata record for the specified identifier.
    /// </summary>
    /// <param name="documentId">Unique identifier of the document.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous read operation.</param>
    /// <returns>The stored document record when found; otherwise, <see langword="null"/>.</returns>
    Task<StoredDocumentRecord?> GetDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a stored section record by document identifier and unified page or worksheet key.
    /// </summary>
    /// <param name="documentId">Unique identifier of the parent document.</param>
    /// <param name="pageOrSheetKey">One-based page/slide number string or worksheet name.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous read operation.</param>
    /// <returns>The matching section record when found; otherwise, <see langword="null"/>.</returns>
    Task<StoredSectionRecord?> GetSectionAsync(
        string documentId,
        string pageOrSheetKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a document, its stored sections, and its tracked chunk identifiers from the store.
    /// </summary>
    /// <param name="documentId">Unique identifier of the document to remove.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous delete operation.</param>
    /// <returns>A task representing the asynchronous delete operation.</returns>
    Task DeleteDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists summary information for all knowledge bases present in the store.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the asynchronous query operation.</param>
    /// <returns>Read-only list of knowledge base summaries.</returns>
    Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all vector chunk record keys currently associated with the specified document.
    /// </summary>
    /// <param name="documentId">Unique identifier of the target document.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous lookup operation.</param>
    /// <returns>
    /// Read-only list of vector chunk keys (e.g. <c>{DocumentId}:{ChunkIndex}</c>), or an empty list
    /// when the document is unknown.
    /// </returns>
    Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default);
}
