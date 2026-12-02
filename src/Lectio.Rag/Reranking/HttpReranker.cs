using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Lectio.Rag.Abstractions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lectio.Rag;

/// <summary>
/// HTTP <see cref="IReranker"/> implementation compatible with Cohere, vLLM, Jina, BGE-Reranker,
/// and HuggingFace TEI <c>/rerank</c> JSON endpoints, featuring <see cref="SemaphoreSlim"/> concurrency throttling,
/// exponential backoff retries, and optional graceful fallback to original candidate order.
/// </summary>
public sealed class HttpReranker : IReranker, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly HttpRerankerOptions _options;
    private readonly ILogger<HttpReranker> _logger;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly Uri _rerankEndpoint;
    private readonly bool _ownsHttpClient;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="HttpReranker"/> using an injected <see cref="HttpClient"/> and <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch rerank requests.</param>
    /// <param name="options">Configured HTTP reranker options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public HttpReranker(
        HttpClient httpClient,
        IOptions<HttpRerankerOptions> options,
        ILogger<HttpReranker>? logger = null)
        : this(httpClient, ValidateAndExtractOptions(options), logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HttpReranker"/> using an injected <see cref="HttpClient"/> and direct <see cref="HttpRerankerOptions"/>.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> used to dispatch rerank requests.</param>
    /// <param name="options">Configured HTTP reranker options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public HttpReranker(
        HttpClient httpClient,
        HttpRerankerOptions options,
        ILogger<HttpReranker>? logger = null)
        : this(httpClient, options, logger, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HttpReranker"/> with an internally managed <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="options">Configured HTTP reranker options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public HttpReranker(
        IOptions<HttpRerankerOptions> options,
        ILogger<HttpReranker>? logger = null)
        : this(new HttpClient(), ValidateAndExtractOptions(options), logger, ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HttpReranker"/> with direct options and an internally managed <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="options">Configured HTTP reranker options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public HttpReranker(
        HttpRerankerOptions options,
        ILogger<HttpReranker>? logger = null)
        : this(new HttpClient(), options, logger, ownsHttpClient: true)
    {
    }

    private HttpReranker(
        HttpClient httpClient,
        HttpRerankerOptions options,
        ILogger<HttpReranker>? logger,
        bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<HttpReranker>.Instance;
        _ownsHttpClient = ownsHttpClient;
        _concurrencyGate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
        _rerankEndpoint = ResolveRerankEndpoint(options.Endpoint, options.EndpointPath);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RerankResult>> RerankAsync(
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(candidates);

        if (options?.TopN is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.TopN, "RerankOptions.TopN must be positive when specified.");
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        string effectiveModel = !string.IsNullOrWhiteSpace(options?.Model)
            ? options.Model.Trim()
            : _options.Model;

        string requestJson = SerializeRequest(query, candidates, effectiveModel, options);

        await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                IReadOnlyList<RerankResult> rawResults = await ExecuteWithRetryAsync(
                    requestJson,
                    candidates,
                    cancellationToken).ConfigureAwait(false);

                return ApplyPostFilters(rawResults, options, sortDescending: true);
            }
            catch (Exception ex) when (_options.FallbackToOriginalOrderOnFailure &&
                                       !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                _logger.LogWarning(
                    ex,
                    "Reranker endpoint '{Endpoint}' failed; falling back to original candidate order.",
                    _rerankEndpoint);

                return BuildFallbackResults(candidates, options);
            }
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

    internal static Uri ResolveRerankEndpoint(string endpoint, string? endpointPath)
    {
        Uri baseUri = HttpRetryHelper.ValidateHttpEndpoint(endpoint, nameof(endpoint));
        UriBuilder builder = new(baseUri);
        string currentPath = builder.Path.TrimEnd('/');

        if (!string.IsNullOrWhiteSpace(endpointPath))
        {
            string normalizedOverride = endpointPath.Trim();
            if (Uri.TryCreate(normalizedOverride, UriKind.Absolute, out Uri? absoluteOverride) &&
                (absoluteOverride.Scheme == Uri.UriSchemeHttp || absoluteOverride.Scheme == Uri.UriSchemeHttps))
            {
                return absoluteOverride;
            }

            string cleanOverride = normalizedOverride.TrimStart('/');
            builder.Path = string.IsNullOrEmpty(currentPath)
                ? $"/{cleanOverride}"
                : $"{currentPath}/{cleanOverride}";
            return builder.Uri;
        }

        if (currentPath.EndsWith("/rerank", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = currentPath;
            return builder.Uri;
        }

        if (currentPath.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
            currentPath.EndsWith("/v2", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = $"{currentPath}/rerank";
            return builder.Uri;
        }

        builder.Path = string.IsNullOrEmpty(currentPath) ? "/v1/rerank" : $"{currentPath}/v1/rerank";
        return builder.Uri;
    }

    private static HttpRerankerOptions ValidateAndExtractOptions(IOptions<HttpRerankerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Value;
    }

    private async Task<IReadOnlyList<RerankResult>> ExecuteWithRetryAsync(
        string requestJson,
        IReadOnlyList<RerankCandidate> candidates,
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
                    return ParseRerankResults(responseBody, candidates);
                }

                bool isLastAttempt = attempt >= _options.MaxRetries;
                if (!HttpRetryHelper.IsTransientStatusCode(response.StatusCode) || isLastAttempt)
                {
                    string truncatedError = HttpRetryHelper.TruncateForDiagnostics(responseBody);
                    throw new HttpRequestException(
                        $"Rerank API request failed with status {(int)response.StatusCode} ({response.StatusCode}): {truncatedError}",
                        inner: null,
                        statusCode: response.StatusCode);
                }

                _logger.LogWarning(
                    "Transient rerank API response {StatusCode} on attempt {Attempt}/{MaxAttempts}. Retrying.",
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
                        $"Rerank API request timed out after {attemptTimeout.TotalSeconds:0.##}s across {attempt + 1} attempt(s).",
                        ex);
                }

                _logger.LogWarning(
                    ex,
                    "Rerank API request timed out after {TimeoutSeconds}s on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attemptTimeout.TotalSeconds,
                    attempt + 1,
                    maxAttempts);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && attempt < _options.MaxRetries)
            {
                _logger.LogWarning(
                    ex,
                    "Network error calling rerank API on attempt {Attempt}/{MaxAttempts}. Retrying.",
                    attempt + 1,
                    maxAttempts);
            }

            TimeSpan delay = HttpRetryHelper.ComputeBackoffDelay(_options.RetryBaseDelay, attempt);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Rerank API execution exited retry loop unexpectedly.");
    }

    private HttpRequestMessage CreateHttpRequest(string requestJson)
    {
        HttpRequestMessage request = new(HttpMethod.Post, _rerankEndpoint)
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
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        string model,
        RerankOptions? options)
    {
        string[] documents = new string[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            documents[i] = candidates[i].Text;
        }

        if (options?.AdditionalProperties is not { Count: > 0 })
        {
            var payload = new
            {
                model,
                query,
                documents,
                top_n = options?.TopN,
            };

            return JsonSerializer.Serialize(payload, JsonOptions);
        }

        Dictionary<string, object?> payloadDict = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> entry in options.AdditionalProperties)
        {
            payloadDict[entry.Key] = entry.Value;
        }

        payloadDict["model"] = model;
        payloadDict["query"] = query;
        payloadDict["documents"] = documents;
        if (options.TopN.HasValue)
        {
            payloadDict["top_n"] = options.TopN.Value;
        }

        return JsonSerializer.Serialize(payloadDict, JsonOptions);
    }

    private static IReadOnlyList<RerankResult> ParseRerankResults(
        string responseBody,
        IReadOnlyList<RerankCandidate> candidates)
    {
        using JsonDocument doc = JsonDocument.Parse(responseBody);
        JsonElement root = doc.RootElement;

        JsonElement resultsArray;
        if (root.ValueKind == JsonValueKind.Array)
        {
            resultsArray = root;
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 root.TryGetProperty("results", out JsonElement resultsElement) &&
                 resultsElement.ValueKind == JsonValueKind.Array)
        {
            resultsArray = resultsElement;
        }
        else
        {
            throw new InvalidOperationException("Rerank API response did not contain a 'results' array.");
        }

        List<RerankResult> parsed = new(resultsArray.GetArrayLength());
        foreach (JsonElement item in resultsArray.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("index", out JsonElement indexElement) ||
                !indexElement.TryGetInt32(out int index))
            {
                throw new InvalidOperationException("Rerank API result item did not contain a valid integer 'index'.");
            }

            if (index < 0 || index >= candidates.Count)
            {
                throw new InvalidOperationException(
                    $"Rerank API returned out-of-range candidate index {index} for {candidates.Count} candidates.");
            }

            double score;
            if (item.TryGetProperty("relevance_score", out JsonElement relevanceEl) &&
                relevanceEl.TryGetDouble(out double relevanceScore))
            {
                score = relevanceScore;
            }
            else if (item.TryGetProperty("score", out JsonElement scoreEl) &&
                     scoreEl.TryGetDouble(out double rawScore))
            {
                score = rawScore;
            }
            else
            {
                throw new InvalidOperationException(
                    $"Rerank API result item for index {index} did not contain 'relevance_score' or 'score'.");
            }

            parsed.Add(new RerankResult
            {
                Id = candidates[index].Id,
                OriginalIndex = index,
                Score = score,
            });
        }

        return parsed;
    }

    private static IReadOnlyList<RerankResult> BuildFallbackResults(
        IReadOnlyList<RerankCandidate> candidates,
        RerankOptions? options)
    {
        List<RerankResult> fallback = new(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            fallback.Add(new RerankResult
            {
                Id = candidates[i].Id,
                OriginalIndex = i,
                Score = candidates[i].InitialScore ?? 0d,
            });
        }

        return ApplyPostFilters(fallback, options, sortDescending: false);
    }

    private static IReadOnlyList<RerankResult> ApplyPostFilters(
        IReadOnlyList<RerankResult> results,
        RerankOptions? options,
        bool sortDescending)
    {
        IEnumerable<RerankResult> query = results;

        if (options?.MinScore is { } minScore)
        {
            query = query.Where(r => r.Score >= minScore);
        }

        if (sortDescending)
        {
            query = query
                .OrderByDescending(static r => r.Score)
                .ThenBy(static r => r.OriginalIndex);
        }

        if (options?.TopN is { } topN)
        {
            query = query.Take(topN);
        }

        return [.. query];
    }
}
