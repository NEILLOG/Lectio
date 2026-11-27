using Lectio.Abstractions;

namespace Lectio.Vision;

/// <summary>
/// Configuration options for <see cref="OpenAiCompatibleVisionExtractor"/> targeting OpenAI Chat Completions compatible endpoints
/// (such as vLLM, SGLang, Ollama, or cloud OpenAI APIs).
/// </summary>
public sealed class OpenAiVisionOptions
{
    /// <summary>
    /// Base endpoint URL or full Chat Completions URL (e.g. <c>http://localhost:8000/v1</c> or <c>https://api.openai.com/v1</c>).
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:8000/v1";

    /// <summary>
    /// Optional bearer API key sent in the <c>Authorization</c> header when provided.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Vision-language model identifier passed in the Chat Completions request payload.
    /// </summary>
    public string Model { get; set; } = "gpt-4o-mini";

    /// <summary>
    /// Maximum number of concurrent vision requests allowed across the extractor instance. Defaults to <c>2</c>.
    /// </summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>
    /// Per-attempt HTTP request timeout in seconds when <see cref="RequestTimeout"/> is not set. Defaults to <c>60</c>.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Optional explicit per-attempt request timeout overriding <see cref="TimeoutSeconds"/>.
    /// </summary>
    public TimeSpan? RequestTimeout { get; set; }

    /// <summary>
    /// Maximum number of completion tokens requested from the vision model. Defaults to <c>2048</c>.
    /// </summary>
    public int MaxTokens { get; set; } = 2048;

    /// <summary>
    /// Maximum number of retry attempts for transient failures (HTTP 429, 5xx, network errors, and per-attempt timeouts). Defaults to <c>2</c>.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Base delay used for exponential backoff between retry attempts. Defaults to <c>500ms</c>.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Sampling temperature passed to the vision model. Defaults to <c>0.0</c> for deterministic extraction.
    /// </summary>
    public double Temperature { get; set; }

    /// <summary>
    /// Optional system prompt prepended to the Chat Completions <c>messages</c> array when non-empty.
    /// </summary>
    public string? SystemPrompt { get; set; }

    /// <summary>
    /// Optional task-specific prompt overrides keyed by <see cref="VisionTaskType"/>.
    /// </summary>
    public IDictionary<VisionTaskType, string> CustomPrompts { get; set; } = new Dictionary<VisionTaskType, string>();

    internal TimeSpan EffectiveTimeout => RequestTimeout ?? TimeSpan.FromSeconds(TimeoutSeconds);

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(Model);

        if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Endpoint '{Endpoint}' must be an absolute HTTP or HTTPS URI.", nameof(Endpoint));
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

        if (MaxTokens < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTokens), MaxTokens, "MaxTokens must be at least 1.");
        }

        if (MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRetries), MaxRetries, "MaxRetries cannot be negative.");
        }

        if (RetryBaseDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RetryBaseDelay), RetryBaseDelay, "RetryBaseDelay cannot be negative.");
        }

        if (double.IsNaN(Temperature) || double.IsInfinity(Temperature) || Temperature < 0.0 || Temperature > 2.0)
        {
            throw new ArgumentOutOfRangeException(nameof(Temperature), Temperature, "Temperature must be between 0.0 and 2.0.");
        }
    }
}
