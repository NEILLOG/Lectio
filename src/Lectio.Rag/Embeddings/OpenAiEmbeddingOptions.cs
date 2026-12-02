namespace Lectio.Rag;

/// <summary>
/// Configuration options for <see cref="OpenAiCompatibleEmbeddingGenerator"/> targeting OpenAI
/// <c>/v1/embeddings</c> compatible endpoints (vLLM, SGLang, Ollama, OpenAI, Azure OpenAI).
/// </summary>
public sealed class OpenAiEmbeddingOptions
{
    /// <summary>
    /// Base endpoint URL or full embeddings URL (e.g. <c>http://localhost:8000/v1</c> or <c>https://api.openai.com/v1</c>).
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:8000/v1";

    /// <summary>
    /// Optional bearer API key sent in the <c>Authorization</c> header when provided.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Embedding model identifier passed in the request payload.
    /// </summary>
    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>
    /// Optional output vector dimensions requested from models that support Matryoshka/truncated embeddings.
    /// </summary>
    public int? Dimensions { get; set; }

    /// <summary>
    /// Maximum number of input strings sent in a single HTTP embeddings request. Defaults to <c>32</c>.
    /// </summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>
    /// Maximum number of concurrent HTTP embedding requests allowed across the generator instance. Defaults to <c>4</c>.
    /// </summary>
    public int MaxConcurrency { get; set; } = 4;

    /// <summary>
    /// Per-attempt HTTP request timeout in seconds when <see cref="RequestTimeout"/> is not set. Defaults to <c>60</c>.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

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

    internal TimeSpan EffectiveTimeout => RequestTimeout ?? TimeSpan.FromSeconds(TimeoutSeconds);

    internal void Validate()
    {
        HttpRetryHelper.ValidateHttpEndpoint(Endpoint, nameof(Endpoint));
        ArgumentException.ThrowIfNullOrWhiteSpace(Model);

        if (Dimensions is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Dimensions), Dimensions, "Dimensions must be positive when specified.");
        }

        if (BatchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "BatchSize must be at least 1.");
        }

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
