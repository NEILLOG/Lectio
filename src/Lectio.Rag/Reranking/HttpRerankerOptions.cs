namespace Lectio.Rag;

/// <summary>
/// Configuration options for <see cref="HttpReranker"/> targeting HTTP cross-encoder reranking endpoints
/// (Cohere, vLLM, Jina, BGE-Reranker, HuggingFace TEI).
/// </summary>
public sealed class HttpRerankerOptions
{
    /// <summary>
    /// Base endpoint URL or full rerank URL (e.g. <c>http://localhost:8001/v1</c> or <c>https://api.cohere.com/v1</c>).
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:8001/v1";

    /// <summary>
    /// Optional explicit relative path overriding automatic <c>/v1/rerank</c> resolution (e.g. <c>/rerank</c> or <c>/v2/rerank</c>).
    /// </summary>
    public string? EndpointPath { get; set; }

    /// <summary>
    /// Optional bearer API key sent in the <c>Authorization</c> header when provided.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Default reranker model identifier passed in the request payload.
    /// </summary>
    public string Model { get; set; } = "BAAI/bge-reranker-v2-m3";

    /// <summary>
    /// Maximum number of concurrent rerank HTTP requests allowed across the reranker instance. Defaults to <c>2</c>.
    /// </summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>
    /// Per-attempt HTTP request timeout in seconds when <see cref="RequestTimeout"/> is not set. Defaults to <c>30</c>.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Optional explicit per-attempt request timeout overriding <see cref="TimeoutSeconds"/>.
    /// </summary>
    public TimeSpan? RequestTimeout { get; set; }

    /// <summary>
    /// Maximum number of retry attempts for transient failures (HTTP 429, 5xx, network errors, and per-attempt timeouts). Defaults to <c>2</c>.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Base delay used for exponential backoff between retry attempts. Defaults to <c>500ms</c>.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Indicates whether the reranker should log a warning and fall back to the input candidate order
    /// (preserving <c>InitialScore</c> while still applying <c>TopN</c> and <c>MinScore</c>) if the HTTP call fails.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool FallbackToOriginalOrderOnFailure { get; set; }

    internal TimeSpan EffectiveTimeout => RequestTimeout ?? TimeSpan.FromSeconds(TimeoutSeconds);

    internal void Validate()
    {
        HttpRetryHelper.ValidateHttpEndpoint(Endpoint, nameof(Endpoint));
        ArgumentException.ThrowIfNullOrWhiteSpace(Model);

        if (MaxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency), MaxConcurrency, "MaxConcurrency must be at least 1.");
        }

        if (RequestTimeout is { } customTimeout)
        {
            if (customTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(RequestTimeout), customTimeout, "RequestTimeout must be positive.");
            }
        }
        else if (TimeoutSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds), TimeoutSeconds, "TimeoutSeconds must be at least 1.");
        }

        if (MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRetries), MaxRetries, "MaxRetries cannot be negative.");
        }

        if (RetryBaseDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RetryBaseDelay), RetryBaseDelay, "RetryBaseDelay cannot be negative.");
        }
    }
}
