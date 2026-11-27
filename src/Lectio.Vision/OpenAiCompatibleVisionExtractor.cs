using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Lectio.Abstractions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lectio.Vision;

/// <summary>
/// OpenAI Chat Completions compatible <see cref="IVisionExtractor"/> implementation with
/// <see cref="SemaphoreSlim"/> concurrency throttling, per-request timeout protection,
/// and exponential backoff retries for transient failures.
/// </summary>
public sealed class OpenAiCompatibleVisionExtractor : IVisionExtractor, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly OpenAiVisionOptions _options;
    private readonly ILogger<OpenAiCompatibleVisionExtractor> _logger;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly Uri _completionsEndpoint;
    private readonly bool _ownsHttpClient;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleVisionExtractor"/> using an injected <see cref="HttpClient"/> and <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch requests (lifecycle managed by the caller or DI container).</param>
    /// <param name="options">Configured OpenAI vision options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleVisionExtractor(
        HttpClient httpClient,
        IOptions<OpenAiVisionOptions> options,
        ILogger<OpenAiCompatibleVisionExtractor>? logger = null)
        : this(httpClient, ValidateAndExtractOptions(options), logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleVisionExtractor"/> using an injected <see cref="HttpClient"/> and direct <see cref="OpenAiVisionOptions"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch requests (lifecycle managed by the caller).</param>
    /// <param name="options">Configured OpenAI vision options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleVisionExtractor(
        HttpClient httpClient,
        OpenAiVisionOptions options,
        ILogger<OpenAiCompatibleVisionExtractor>? logger = null)
        : this(httpClient, options, logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleVisionExtractor"/> with an internally managed <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="options">Configured OpenAI vision options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleVisionExtractor(
        IOptions<OpenAiVisionOptions> options,
        ILogger<OpenAiCompatibleVisionExtractor>? logger = null)
        : this(new HttpClient(), ValidateAndExtractOptions(options), logger, ownsHttpClient: true)
    {
    }

    private OpenAiCompatibleVisionExtractor(
        HttpClient httpClient,
        OpenAiVisionOptions options,
        ILogger<OpenAiCompatibleVisionExtractor>? logger,
        bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<OpenAiCompatibleVisionExtractor>.Instance;
        _ownsHttpClient = ownsHttpClient;
        _concurrencyGate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
        _completionsEndpoint = ResolveCompletionsEndpoint(options.Endpoint);
    }

    /// <inheritdoc />
    public async Task<VisionResult> ExtractAsync(
        ReadOnlyMemory<byte> imageBytes,
        VisionTaskType taskType,
        VisionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (imageBytes.IsEmpty)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }

        string mimeType = ImageMimeTypeDetector.ResolveMimeType(imageBytes.Span, context);
        string dataUri = $"data:{mimeType};base64,{Convert.ToBase64String(imageBytes.Span)}";
        string prompt = VisionPromptCatalog.BuildPrompt(taskType, context, _options.CustomPrompts);
        string requestJson = SerializeChatCompletionRequest(prompt, dataUri);

        await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteWithRetryAsync(requestJson, taskType, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    /// <summary>
    /// Releases the internal concurrency semaphore and any internally owned <see cref="HttpClient"/>.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _concurrencyGate.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    internal static Uri ResolveCompletionsEndpoint(string endpoint)
    {
        string trimmed = endpoint.Trim().TrimEnd('/');

        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(trimmed, UriKind.Absolute);
        }

        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri($"{trimmed}/chat/completions", UriKind.Absolute);
        }

        return new Uri($"{trimmed}/v1/chat/completions", UriKind.Absolute);
    }

    private static OpenAiVisionOptions ValidateAndExtractOptions(IOptions<OpenAiVisionOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Value;
    }

    private async Task<VisionResult> ExecuteWithRetryAsync(
        string requestJson,
        VisionTaskType taskType,
        CancellationToken cancellationToken)
    {
        TimeSpan attemptTimeout = _options.EffectiveTimeout;
        int maxAttempts = _options.MaxRetries + 1;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(attemptTimeout);

            try
            {
                using HttpRequestMessage request = CreateHttpRequest(requestJson);
                using HttpResponseMessage response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                string responseBody = await response.Content
                    .ReadAsStringAsync(timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    return ParseVisionResult(responseBody, taskType);
                }

                bool isLastAttempt = attempt >= _options.MaxRetries;
                if (!IsTransientStatusCode(response.StatusCode) || isLastAttempt)
                {
                    string truncatedError = TruncateForDiagnostics(responseBody);
                    throw new HttpRequestException(
                        $"Vision API request failed with status {(int)response.StatusCode} ({response.StatusCode}): {truncatedError}",
                        inner: null,
                        statusCode: response.StatusCode);
                }

                _logger.LogWarning(
                    "Transient vision API response {StatusCode} on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    (int)response.StatusCode,
                    attempt + 1,
                    maxAttempts);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                bool isLastAttempt = attempt >= _options.MaxRetries;
                if (isLastAttempt)
                {
                    throw new TimeoutException(
                        $"Vision API request timed out after {attemptTimeout.TotalSeconds:0.##}s across {attempt + 1} attempt(s).",
                        ex);
                }

                _logger.LogWarning(
                    ex,
                    "Vision API request timed out after {TimeoutSeconds}s on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attemptTimeout.TotalSeconds,
                    attempt + 1,
                    maxAttempts);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && attempt < _options.MaxRetries)
            {
                _logger.LogWarning(
                    ex,
                    "Network error calling vision API on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attempt + 1,
                    maxAttempts);
            }

            TimeSpan delay = ComputeBackoffDelay(attempt);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Vision API execution exited retry loop unexpectedly.");
    }

    private HttpRequestMessage CreateHttpRequest(string requestJson)
    {
        HttpRequestMessage request = new(HttpMethod.Post, _completionsEndpoint)
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey.Trim());
        }

        return request;
    }

    private string SerializeChatCompletionRequest(string prompt, string dataUri)
    {
        List<object> messages = [];

        if (!string.IsNullOrWhiteSpace(_options.SystemPrompt))
        {
            messages.Add(new
            {
                role = "system",
                content = _options.SystemPrompt.Trim(),
            });
        }

        messages.Add(new
        {
            role = "user",
            content = new object[]
            {
                new
                {
                    type = "text",
                    text = prompt,
                },
                new
                {
                    type = "image_url",
                    image_url = new
                    {
                        url = dataUri,
                    },
                },
            },
        });

        var payload = new
        {
            model = _options.Model,
            messages,
            max_tokens = _options.MaxTokens,
            temperature = _options.Temperature,
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private VisionResult ParseVisionResult(string responseBody, VisionTaskType taskType)
    {
        using JsonDocument doc = JsonDocument.Parse(responseBody);
        JsonElement root = doc.RootElement;

        string? responseModel = root.TryGetProperty("model", out JsonElement modelElement) &&
                                modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString()
            : _options.Model;

        if (!root.TryGetProperty("choices", out JsonElement choicesElement) ||
            choicesElement.ValueKind != JsonValueKind.Array ||
            choicesElement.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Vision API response did not contain any choices.");
        }

        JsonElement firstChoice = choicesElement[0];
        List<string> warnings = [];

        if (firstChoice.TryGetProperty("finish_reason", out JsonElement finishReasonElement) &&
            finishReasonElement.ValueKind == JsonValueKind.String &&
            string.Equals(finishReasonElement.GetString(), "length", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Vision model response was truncated because max_tokens was reached (finish_reason=length).");
        }

        if (!firstChoice.TryGetProperty("message", out JsonElement messageElement) ||
            messageElement.ValueKind != JsonValueKind.Object ||
            !messageElement.TryGetProperty("content", out JsonElement contentElement))
        {
            throw new InvalidOperationException("Vision API response choice did not contain message.content.");
        }

        string content = ExtractMessageContent(contentElement);

        int? promptTokens = null;
        int? completionTokens = null;
        if (root.TryGetProperty("usage", out JsonElement usageElement) &&
            usageElement.ValueKind == JsonValueKind.Object)
        {
            if (usageElement.TryGetProperty("prompt_tokens", out JsonElement promptTokensElement) &&
                promptTokensElement.TryGetInt32(out int parsedPromptTokens))
            {
                promptTokens = parsedPromptTokens;
            }

            if (usageElement.TryGetProperty("completion_tokens", out JsonElement completionTokensElement) &&
                completionTokensElement.TryGetInt32(out int parsedCompletionTokens))
            {
                completionTokens = parsedCompletionTokens;
            }
        }

        return new VisionResult
        {
            Content = content,
            TaskType = taskType,
            Model = responseModel,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            Warnings = warnings,
        };
    }

    private static string ExtractMessageContent(JsonElement contentElement)
    {
        switch (contentElement.ValueKind)
        {
            case JsonValueKind.String:
                return contentElement.GetString() ?? string.Empty;

            case JsonValueKind.Array:
            {
                StringBuilder builder = new();
                foreach (JsonElement part in contentElement.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(part.GetString());
                    }
                    else if (part.ValueKind == JsonValueKind.Object &&
                             part.TryGetProperty("text", out JsonElement textElement) &&
                             textElement.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(textElement.GetString());
                    }
                }

                return builder.ToString();
            }

            default:
                throw new InvalidOperationException(
                    $"Vision API response message.content had unexpected JSON kind '{contentElement.ValueKind}'.");
        }
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;
        return statusCode == HttpStatusCode.TooManyRequests || (code >= 500 && code <= 599);
    }

    private TimeSpan ComputeBackoffDelay(int attempt)
    {
        if (_options.RetryBaseDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        int exponent = Math.Min(attempt, 10);
        long multiplier = 1L << exponent;
        return TimeSpan.FromTicks(_options.RetryBaseDelay.Ticks * multiplier);
    }

    private static string TruncateForDiagnostics(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "<empty>";
        }

        const int maxLength = 512;
        string trimmed = body.Trim();
        return trimmed.Length <= maxLength ? trimmed : string.Concat(trimmed.AsSpan(0, maxLength), "...");
    }
}
