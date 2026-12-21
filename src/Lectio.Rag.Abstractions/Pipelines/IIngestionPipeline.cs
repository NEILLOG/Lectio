namespace Lectio.Rag.Abstractions;

/// <summary>
/// End-to-end orchestration contract for parsing, chunking, embedding, and storing documents
/// across vector and metadata stores.
/// </summary>
public interface IIngestionPipeline
{
    /// <summary>
    /// Parses, chunks, embeds, and indexes the specified document stream into the configured stores.
    /// </summary>
    /// <param name="content">Readable stream containing the raw document bytes.</param>
    /// <param name="request">Ingestion identifiers, target knowledge base, and parsing/chunking options.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous ingestion operation.</param>
    /// <returns>An <see cref="IngestionResult"/> summarizing indexed counts, usage, warnings, and timing.</returns>
    Task<IngestionResult> IngestAsync(
        Stream content,
        IngestionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Parses, chunks, embeds, and indexes the specified document stream while reporting progress.
    /// </summary>
    /// <remarks>
    /// The default implementation ignores <paramref name="progress"/> so existing implementations keep working.
    /// Exceptions thrown by <paramref name="progress"/> must not interrupt ingestion, and
    /// <see cref="Lectio.Abstractions.LectioStage.Completed"/> must only be reported after a successful run.
    /// </remarks>
    /// <param name="content">Readable stream containing the raw document bytes.</param>
    /// <param name="request">Ingestion identifiers, target knowledge base, and parsing/chunking options.</param>
    /// <param name="progress">Optional receiver of ingestion progress.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous ingestion operation.</param>
    /// <returns>An <see cref="IngestionResult"/> summarizing indexed counts, usage, warnings, and timing.</returns>
    Task<IngestionResult> IngestAsync(
        Stream content,
        IngestionRequest request,
        IProgress<IngestionProgress>? progress,
        CancellationToken cancellationToken = default) =>
        IngestAsync(content, request, cancellationToken);

    /// <summary>
    /// Deletes a document's vectors and stored metadata/sections from the configured stores.
    /// </summary>
    /// <param name="documentId">Unique identifier of the document to delete.</param>
    /// <param name="collectionName">Optional vector collection name overriding the configured default.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous delete operation.</param>
    /// <returns>A task representing the asynchronous deletion operation.</returns>
    Task DeleteDocumentAsync(
        string documentId,
        string? collectionName = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes all vectors and stored documents/sections of a knowledge base. Deleting an unknown knowledge base is a no-op.
    /// </summary>
    /// <remarks>
    /// The operation is re-entrant: when it fails part-way with a <see cref="Lectio.Abstractions.LectioException"/>,
    /// calling it again completes the remaining cleanup. The default implementation throws <see cref="NotSupportedException"/>.
    /// </remarks>
    /// <param name="knowledgeBaseId">Identifier of the knowledge base to delete.</param>
    /// <param name="collectionName">Optional vector collection name overriding the configured default.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous delete operation.</param>
    /// <returns>A task representing the asynchronous deletion operation.</returns>
    Task DeleteKnowledgeBaseAsync(
        string knowledgeBaseId,
        string? collectionName = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support deleting a knowledge base.");
}
