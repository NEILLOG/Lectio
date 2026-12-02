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
}
