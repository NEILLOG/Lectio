namespace Lectio.Rag.Abstractions;

/// <summary>
/// End-to-end orchestration contract for query embedding, vector similarity recall,
/// metadata filtering, and optional semantic reranking.
/// </summary>
public interface IRetrievalPipeline
{
    /// <summary>
    /// Executes a retrieval query against the configured vector store and optional reranker.
    /// </summary>
    /// <param name="request">Query, filtering, recall, and reranking parameters.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous retrieval operation.</param>
    /// <returns>A <see cref="RetrievalResult"/> containing ordered hits and execution metadata.</returns>
    Task<RetrievalResult> RetrieveAsync(
        RetrievalRequest request,
        CancellationToken cancellationToken = default);
}
