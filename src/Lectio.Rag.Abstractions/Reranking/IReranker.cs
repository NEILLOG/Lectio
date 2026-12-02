namespace Lectio.Rag.Abstractions;

/// <summary>
/// Contract for semantic rerankers (e.g. cross-encoder or Cohere/vLLM/TEI rerank endpoints)
/// that re-score recalled candidates against a query.
/// </summary>
public interface IReranker
{
    /// <summary>
    /// Scores and orders candidate texts by semantic relevance to the specified <paramref name="query"/>.
    /// </summary>
    /// <param name="query">Natural language search query.</param>
    /// <param name="candidates">Ordered candidate passages produced by first-stage retrieval.</param>
    /// <param name="options">Optional reranking parameters such as <see cref="RerankOptions.TopN"/> and <see cref="RerankOptions.MinScore"/>.</param>
    /// <param name="cancellationToken">Token to cancel the asynchronous reranking operation.</param>
    /// <returns>
    /// Reranked results ordered by descending <see cref="RerankResult.Score"/>, filtered and truncated according to <paramref name="options"/>.
    /// </returns>
    Task<IReadOnlyList<RerankResult>> RerankAsync(
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default);
}
