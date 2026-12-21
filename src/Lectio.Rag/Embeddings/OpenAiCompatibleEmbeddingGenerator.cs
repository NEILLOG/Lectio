using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lectio.Rag;

/// <summary>
/// OpenAI <c>/v1/embeddings</c> compatible <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/> implementation
/// featuring batch splitting, <see cref="UsageDetails"/> aggregation, <see cref="SemaphoreSlim"/> concurrency
/// throttling, per-attempt timeouts, and exponential backoff retries.
/// </summary>
public sealed class OpenAiCompatibleEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ReservedRequestFields =
        new(["model", "input", "dimensions", "encoding_format"], StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _httpClient;
    private readonly OpenAiEmbeddingOptions _options;
    private readonly ILogger<OpenAiCompatibleEmbeddingGenerator> _logger;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly Uri _embeddingsEndpoint;
    private readonly EmbeddingGeneratorMetadata _metadata;
    private readonly bool _ownsHttpClient;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleEmbeddingGenerator"/> using an injected <see cref="HttpClient"/> and <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch embedding requests.</param>
    /// <param name="options">Configured OpenAI embedding options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleEmbeddingGenerator(
        HttpClient httpClient,
        IOptions<OpenAiEmbeddingOptions> options,
        ILogger<OpenAiCompatibleEmbeddingGenerator>? logger = null)
        : this(httpClient, ValidateAndExtractOptions(options), logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleEmbeddingGenerator"/> using an injected <see cref="HttpClient"/> and direct <see cref="OpenAiEmbeddingOptions"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch embedding requests.</param>
    /// <param name="options">Configured OpenAI embedding options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleEmbeddingGenerator(
        HttpClient httpClient,
        OpenAiEmbeddingOptions options,
        ILogger<OpenAiCompatibleEmbeddingGenerator>? logger = null)
        : this(httpClient, options, logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleEmbeddingGenerator"/> with an internally managed <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="options">Configured OpenAI embedding options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleEmbeddingGenerator(
        IOptions<OpenAiEmbeddingOptions> options,
        ILogger<OpenAiCompatibleEmbeddingGenerator>? logger = null)
        : this(new HttpClient(), ValidateAndExtractOptions(options), logger, ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="OpenAiCompatibleEmbeddingGenerator"/> with direct options and an internally managed <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="options">Configured OpenAI embedding options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenAiCompatibleEmbeddingGenerator(
        OpenAiEmbeddingOptions options,
        ILogger<OpenAiCompatibleEmbeddingGenerator>? logger = null)
        : this(new HttpClient(), options, logger, ownsHttpClient: true)
    {
    }

    private OpenAiCompatibleEmbeddingGenerator(
        HttpClient httpClient,
        OpenAiEmbeddingOptions options,
        ILogger<OpenAiCompatibleEmbeddingGenerator>? logger,
        bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<OpenAiCompatibleEmbeddingGenerator>.Instance;
        _ownsHttpClient = ownsHttpClient;
        _concurrencyGate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
        _embeddingsEndpoint = ResolveEmbeddingsEndpoint(options.Endpoint);
        _metadata = new EmbeddingGeneratorMetadata(
            providerName: "openai-compatible",
            providerUri: _embeddingsEndpoint,
            defaultModelId: options.Model,
            defaultModelDimensions: options.Dimensions);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Entries of <see cref="EmbeddingGenerationOptions.AdditionalProperties"/> are added as top-level fields of the
    /// request body. Fields owned by this generator (<c>model</c>, <c>input</c>, <c>dimensions</c>,
    /// <c>encoding_format</c>) cannot be overridden and cause an <see cref="ArgumentException"/>.
    /// </remarks>
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(values);

        IReadOnlyList<string> inputs = values as IReadOnlyList<string> ?? [.. values];
        if (inputs.Count == 0)
        {
            return new GeneratedEmbeddings<Embedding<float>>();
        }

        string effectiveModel = !string.IsNullOrWhiteSpace(options?.ModelId)
            ? options.ModelId.Trim()
            : _options.Model;

        int? effectiveDimensions = options?.Dimensions ?? _options.Dimensions;
        if (effectiveDimensions is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                effectiveDimensions,
                "Embedding dimensions must be positive when specified.");
        }

        Dictionary<string, JsonElement>? additionalFields = SerializeAdditionalFields(options);

        int batchSize = _options.BatchSize;
        if (inputs.Count <= batchSize)
        {
            BatchResult singleResult = await ExecuteBatchAsync(
                inputs,
                effectiveModel,
                effectiveDimensions,
                additionalFields,
                cancellationToken).ConfigureAwait(false);

            return new GeneratedEmbeddings<Embedding<float>>(singleResult.Embeddings)
            {
                Usage = singleResult.Usage,
            };
        }

        List<IReadOnlyList<string>> batches = [];
        for (int offset = 0; offset < inputs.Count; offset += batchSize)
        {
            int count = Math.Min(batchSize, inputs.Count - offset);
            string[] batch = new string[count];
            for (int i = 0; i < count; i++)
            {
                batch[i] = inputs[offset + i];
            }

            batches.Add(batch);
        }

        Task<BatchResult>[] batchTasks = new Task<BatchResult>[batches.Count];
        for (int i = 0; i < batches.Count; i++)
        {
            IReadOnlyList<string> batch = batches[i];
            batchTasks[i] = ExecuteBatchAsync(batch, effectiveModel, effectiveDimensions, additionalFields, cancellationToken);
        }

        BatchResult[] batchResults = await Task.WhenAll(batchTasks).ConfigureAwait(false);

        GeneratedEmbeddings<Embedding<float>> combined = new(inputs.Count);
        UsageDetails? aggregatedUsage = null;

        foreach (BatchResult batchResult in batchResults)
        {
            combined.AddRange(batchResult.Embeddings);
            if (batchResult.Usage is not null)
            {
                aggregatedUsage ??= new UsageDetails();
                aggregatedUsage.Add(batchResult.Usage);
            }
        }

        combined.Usage = aggregatedUsage;
        return combined;
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType == typeof(EmbeddingGeneratorMetadata))
        {
            return _metadata;
        }

        return serviceType.IsInstanceOfType(this) ? this : null;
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

    internal static Uri ResolveEmbeddingsEndpoint(string endpoint)
    {
        Uri baseUri = HttpRetryHelper.ValidateHttpEndpoint(endpoint, nameof(endpoint));
        UriBuilder builder = new(baseUri);

        string path = builder.Path.TrimEnd('/');
        if (path.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = path;
            return builder.Uri;
        }

        if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/openai/deployments/", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = $"{path}/embeddings";
            return builder.Uri;
        }

        builder.Path = string.IsNullOrEmpty(path) ? "/v1/embeddings" : $"{path}/v1/embeddings";
        return builder.Uri;
    }

    private static OpenAiEmbeddingOptions ValidateAndExtractOptions(IOptions<OpenAiEmbeddingOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Value;
    }

    private async Task<BatchResult> ExecuteBatchAsync(
        IReadOnlyList<string> batch,
        string model,
        int? dimensions,
        Dictionary<string, JsonElement>? additionalFields,
        CancellationToken cancellationToken)
    {
        string requestJson = SerializeRequest(batch, model, dimensions, additionalFields);

        await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteWithRetryAsync(requestJson, batch.Count, model, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private async Task<BatchResult> ExecuteWithRetryAsync(
        string requestJson,
        int expectedCount,
        string requestedModel,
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
                    return ParseEmbeddingsResponse(responseBody, expectedCount, requestedModel);
                }

                bool isLastAttempt = attempt >= _options.MaxRetries;
                if (!HttpRetryHelper.IsTransientStatusCode(response.StatusCode) || isLastAttempt)
                {
                    string truncatedError = HttpRetryHelper.TruncateForDiagnostics(responseBody);
                    throw new HttpRequestException(
                        $"Embeddings API request failed with status {(int)response.StatusCode} ({response.StatusCode}): {truncatedError}",
                        inner: null,
                        statusCode: response.StatusCode);
                }

                _logger.LogWarning(
                    "Transient embeddings API response {StatusCode} on attempt {Attempt}/{MaxAttempts}. Retrying.",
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
                        $"Embeddings API request timed out after {attemptTimeout.TotalSeconds:0.##}s across {attempt + 1} attempt(s).",
                        ex);
                }

                _logger.LogWarning(
                    ex,
                    "Embeddings API request timed out after {TimeoutSeconds}s on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attemptTimeout.TotalSeconds,
                    attempt + 1,
                    maxAttempts);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && attempt < _options.MaxRetries)
            {
                _logger.LogWarning(
                    ex,
                    "Network error calling embeddings API on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attempt + 1,
                    maxAttempts);
            }

            TimeSpan delay = HttpRetryHelper.ComputeBackoffDelay(_options.RetryBaseDelay, attempt);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Embeddings API execution exited retry loop unexpectedly.");
    }

    private HttpRequestMessage CreateHttpRequest(string requestJson)
    {
        HttpRequestMessage request = new(HttpMethod.Post, _embeddingsEndpoint)
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey.Trim());
        }

        return request;
    }

    private static string SerializeRequest(
        IReadOnlyList<string> inputs,
        string model,
        int? dimensions,
        Dictionary<string, JsonElement>? additionalFields)
    {
        EmbeddingsRequest payload = new()
        {
            Model = model,
            Input = inputs,
            Dimensions = dimensions,
            AdditionalFields = additionalFields,
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static Dictionary<string, JsonElement>? SerializeAdditionalFields(EmbeddingGenerationOptions? options)
    {
        if (options?.AdditionalProperties is not { Count: > 0 } properties)
        {
            return null;
        }

        Dictionary<string, JsonElement> fields = new(properties.Count, StringComparer.Ordinal);
        foreach ((string name, object? value) in properties)
        {
            if (string.IsNullOrWhiteSpace(name) || ReservedRequestFields.Contains(name.Trim()))
            {
                throw new ArgumentException(
                    $"Additional embedding property '{name}' is empty or conflicts with a reserved request field.",
                    nameof(options));
            }

            fields[name] = JsonSerializer.SerializeToElement(value);
        }

        return fields;
    }

    private static BatchResult ParseEmbeddingsResponse(
        string responseBody,
        int expectedCount,
        string requestedModel)
    {
        using JsonDocument doc = JsonDocument.Parse(responseBody);
        JsonElement root = doc.RootElement;

        string? responseModel = root.TryGetProperty("model", out JsonElement modelElement) &&
                                modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString()
            : requestedModel;

        if (!root.TryGetProperty("data", out JsonElement dataElement) ||
            dataElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Embeddings API response did not contain a 'data' array.");
        }

        int arrayLength = dataElement.GetArrayLength();
        if (arrayLength != expectedCount)
        {
            throw new InvalidOperationException(
                $"Embeddings API returned {arrayLength} embedding(s), expected {expectedCount}.");
        }

        List<(int Index, Embedding<float> Embedding)> indexed = new(arrayLength);
        int position = 0;
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;

        foreach (JsonElement item in dataElement.EnumerateArray())
        {
            int index = item.TryGetProperty("index", out JsonElement indexElement) &&
                        indexElement.TryGetInt32(out int parsedIndex)
                ? parsedIndex
                : position;

            if (!item.TryGetProperty("embedding", out JsonElement vectorElement) ||
                vectorElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"Embeddings API response item at position {position} did not contain an 'embedding' array.");
            }

            float[] vector = new float[vectorElement.GetArrayLength()];
            int v = 0;
            foreach (JsonElement component in vectorElement.EnumerateArray())
            {
                vector[v++] = component.GetSingle();
            }

            indexed.Add((index, new Embedding<float>(vector)
            {
                ModelId = responseModel,
                CreatedAt = createdAt,
            }));
            position++;
        }

        indexed.Sort(static (a, b) => a.Index.CompareTo(b.Index));

        Embedding<float>[] ordered = new Embedding<float>[indexed.Count];
        for (int i = 0; i < indexed.Count; i++)
        {
            ordered[i] = indexed[i].Embedding;
        }

        UsageDetails? usage = ParseUsage(root);
        return new BatchResult(ordered, usage);
    }

    private static UsageDetails? ParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out JsonElement usageElement) ||
            usageElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        long? promptTokens = usageElement.TryGetProperty("prompt_tokens", out JsonElement promptEl) &&
                             promptEl.TryGetInt64(out long parsedPrompt)
            ? parsedPrompt
            : null;

        long? totalTokens = usageElement.TryGetProperty("total_tokens", out JsonElement totalEl) &&
                            totalEl.TryGetInt64(out long parsedTotal)
            ? parsedTotal
            : promptTokens;

        if (promptTokens is null && totalTokens is null)
        {
            return null;
        }

        return new UsageDetails
        {
            InputTokenCount = promptTokens,
            TotalTokenCount = totalTokens,
        };
    }

    private sealed class EmbeddingsRequest
    {
        [JsonPropertyName("model")]
        public required string Model { get; init; }

        [JsonPropertyName("input")]
        public required IReadOnlyList<string> Input { get; init; }

        [JsonPropertyName("dimensions")]
        public int? Dimensions { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalFields { get; init; }
    }

    private sealed record BatchResult(Embedding<float>[] Embeddings, UsageDetails? Usage);
}
