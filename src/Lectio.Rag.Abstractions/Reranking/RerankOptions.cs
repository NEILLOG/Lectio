namespace Lectio.Rag.Abstractions;

/// <summary>
/// Options controlling a reranking request executed via <see cref="IReranker"/>.
/// </summary>
public sealed record RerankOptions
{
    /// <summary>
    /// Optional maximum number of top-scoring results to return after reranking.
    /// </summary>
    public int? TopN { get; init; }

    /// <summary>
    /// Optional minimum relevance score threshold; candidates scoring below this value are excluded.
    /// </summary>
    public double? MinScore { get; init; }

    /// <summary>
    /// Optional reranker model identifier overriding the provider's configured default model.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    /// Optional provider-specific extra parameters forwarded by compatible reranker implementations.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? AdditionalProperties { get; init; }
}
