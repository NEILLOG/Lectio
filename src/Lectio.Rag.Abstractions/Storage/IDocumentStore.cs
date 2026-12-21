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

    /// <summary>
    /// Lists document records of a knowledge base in a stable order, one page at a time.
    /// </summary>
    /// <remarks>The default implementation throws <see cref="NotSupportedException"/>.</remarks>
    /// <param name="knowledgeBaseId">Identifier of the knowledge base.</param>
    /// <param name="skip">Number of documents to skip; must not be negative.</param>
    /// <param name="take">Maximum number of documents to return; must be positive.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous query operation.</param>
    /// <returns>The requested page, or an empty list when the knowledge base is unknown or the page is past the end.</returns>
    Task<IReadOnlyList<StoredDocumentRecord>> ListDocumentsAsync(
        string knowledgeBaseId,
        int skip = 0,
        int take = 100,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support listing documents.");

    /// <summary>
    /// Deletes all documents, sections, and tracked chunk identifiers of a knowledge base from this store only.
    /// Vectors are not touched; use <see cref="IIngestionPipeline.DeleteKnowledgeBaseAsync"/> to delete both.
    /// </summary>
    /// <remarks>The default implementation throws <see cref="NotSupportedException"/>.</remarks>
    /// <param name="knowledgeBaseId">Identifier of the knowledge base.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous delete operation.</param>
    /// <returns>The number of documents removed.</returns>
    Task<int> DeleteKnowledgeBaseAsync(
        string knowledgeBaseId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support deleting a knowledge base.");

    /// <summary>
    /// Lists the sections of a document without their content, ordered by <see cref="StoredSectionSummary.SectionIndex"/>.
    /// </summary>
    /// <remarks>The default implementation throws <see cref="NotSupportedException"/>.</remarks>
    /// <param name="documentId">Unique identifier of the document.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous query operation.</param>
    /// <returns>The section summaries, or an empty list when the document is unknown.</returns>
    Task<IReadOnlyList<StoredSectionSummary>> ListSectionsAsync(
        string documentId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support listing sections.");

    /// <summary>
    /// Retrieves a stored section by its zero-based index, for example the
    /// <see cref="Lectio.Abstractions.ChunkSourceMetadata.SectionIndex"/> of a retrieval hit.
    /// </summary>
    /// <remarks>The default implementation throws <see cref="NotSupportedException"/>.</remarks>
    /// <param name="documentId">Unique identifier of the parent document.</param>
    /// <param name="sectionIndex">Zero-based section index; must not be negative.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous read operation.</param>
    /// <returns>The section when found; otherwise, <see langword="null"/>.</returns>
    Task<StoredSectionRecord?> GetSectionByIndexAsync(
        string documentId,
        int sectionIndex,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support reading sections by index.");
}
