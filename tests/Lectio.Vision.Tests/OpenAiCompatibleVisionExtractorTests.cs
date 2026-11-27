using System.Net;
using System.Text;
using System.Text.Json;

using Lectio.Abstractions;

using Microsoft.Extensions.Options;

using Xunit;

namespace Lectio.Vision.Tests;

public sealed class OpenAiCompatibleVisionExtractorTests
{
    private static readonly byte[] SamplePngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01];
    private static readonly byte[] SampleJpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
    private static readonly byte[] SampleWebpBytes =
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x00, 0x00, 0x00, 0x00, (byte)'W', (byte)'E', (byte)'B', (byte)'P'];
    private static readonly byte[] SampleGifBytes =
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x01, 0x00];

    [Fact]
    public async Task ExtractAsync_SerializesOpenAiChatCompletionsRequestAndParsesResult()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
        {
            string responseJson = """
                {
                  "id": "chatcmpl-123",
                  "model": "qwen2.5-vl-7b",
                  "choices": [
                    {
                      "index": 0,
                      "message": {
                        "role": "assistant",
                        "content": "# 標題\n\n這是抽取結果"
                      },
                      "finish_reason": "stop"
                    }
                  ],
                  "usage": {
                    "prompt_tokens": 321,
                    "completion_tokens": 89
                  }
                }
                """;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            });
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = new()
        {
            Endpoint = "http://localhost:8000/v1",
            ApiKey = "secret-token-123",
            Model = "qwen2.5-vl-7b",
            MaxTokens = 1024,
            Temperature = 0.1,
            SystemPrompt = "You are a precise document parser.",
            RetryBaseDelay = TimeSpan.FromMilliseconds(1),
        };

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, Options.Create(options));

        VisionResult result = await extractor.ExtractAsync(
            SamplePngBytes,
            VisionTaskType.PdfPageToMarkdown,
            new VisionContext { FileName = "report.pdf", PageNumber = 2 });

        Assert.Equal("# 標題\n\n這是抽取結果", result.Content);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, result.TaskType);
        Assert.Equal("qwen2.5-vl-7b", result.Model);
        Assert.Equal(321, result.PromptTokens);
        Assert.Equal(89, result.CompletionTokens);
        Assert.Empty(result.Warnings);

        CapturedHttpRequest captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal(new Uri("http://localhost:8000/v1/chat/completions"), captured.RequestUri);
        Assert.Equal("Bearer secret-token-123", captured.AuthorizationHeader);

        using JsonDocument reqDoc = JsonDocument.Parse(captured.Body);
        JsonElement root = reqDoc.RootElement;
        Assert.Equal("qwen2.5-vl-7b", root.GetProperty("model").GetString());
        Assert.Equal(1024, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.1, root.GetProperty("temperature").GetDouble(), precision: 3);

        JsonElement messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("You are a precise document parser.", messages[0].GetProperty("content").GetString());

        JsonElement userMessage = messages[1];
        Assert.Equal("user", userMessage.GetProperty("role").GetString());
        JsonElement userContent = userMessage.GetProperty("content");
        Assert.Equal(2, userContent.GetArrayLength());

        Assert.Equal("text", userContent[0].GetProperty("type").GetString());
        string promptText = userContent[0].GetProperty("text").GetString()!;
        Assert.Contains("report.pdf", promptText, StringComparison.Ordinal);
        Assert.Contains("第 2 頁", promptText, StringComparison.Ordinal);

        Assert.Equal("image_url", userContent[1].GetProperty("type").GetString());
        string dataUri = userContent[1].GetProperty("image_url").GetProperty("url").GetString()!;
        Assert.Equal($"data:image/png;base64,{Convert.ToBase64String(SamplePngBytes)}", dataUri);
    }

    [Theory]
    [InlineData("http://localhost:8000", "http://localhost:8000/v1/chat/completions")]
    [InlineData("http://localhost:8000/v1/", "http://localhost:8000/v1/chat/completions")]
    [InlineData("http://localhost:11434/v1/chat/completions", "http://localhost:11434/v1/chat/completions")]
    public async Task ExtractAsync_NormalizesSupportedEndpointFormats(string input, string expected)
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(CreateSuccessResponse("ok")));
        using HttpClient httpClient = new(handler);

        OpenAiVisionOptions options = CreateTestOptions();
        options.Endpoint = input;

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);
        await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr);

        CapturedHttpRequest captured = Assert.Single(handler.Requests);
        Assert.Equal(new Uri(expected), captured.RequestUri);
    }

    [Fact]
    public async Task ExtractAsync_ThrowsObjectDisposedExceptionAfterDispose()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(CreateSuccessResponse("ok")));
        using HttpClient httpClient = new(handler);
        OpenAiCompatibleVisionExtractor extractor = new(httpClient, CreateTestOptions());
        extractor.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr));
    }

    [Fact]
    public void Constructor_ValidatesOptions()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(CreateSuccessResponse("ok")));
        using HttpClient httpClient = new(handler);

        OpenAiVisionOptions badConcurrency = CreateTestOptions();
        badConcurrency.MaxConcurrency = 0;

        Assert.Throws<ArgumentOutOfRangeException>(() => new OpenAiCompatibleVisionExtractor(httpClient, badConcurrency));

        OpenAiVisionOptions badEndpoint = CreateTestOptions();
        badEndpoint.Endpoint = "ftp://localhost:8000/v1";

        Assert.Throws<ArgumentException>(() => new OpenAiCompatibleVisionExtractor(httpClient, badEndpoint));
    }

    [Fact]
    public async Task ExtractAsync_DetectsMimeTypeFromMagicBytesAndHonorsContextOverride()
    {
        List<string> observedDataUris = [];
        using MockHttpMessageHandler handler = new((_, captured, _) =>
        {
            using JsonDocument doc = JsonDocument.Parse(captured.Body);
            string url = doc.RootElement
                .GetProperty("messages")[0]
                .GetProperty("content")[1]
                .GetProperty("image_url")
                .GetProperty("url")
                .GetString()!;
            observedDataUris.Add(url);

            return Task.FromResult(CreateSuccessResponse("ok"));
        });

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, CreateTestOptions());

        await extractor.ExtractAsync(SampleJpegBytes, VisionTaskType.GeneralImageOcr);
        await extractor.ExtractAsync(SampleWebpBytes, VisionTaskType.GeneralImageOcr);
        await extractor.ExtractAsync(SampleGifBytes, VisionTaskType.GeneralImageOcr);
        await extractor.ExtractAsync(
            SampleJpegBytes,
            VisionTaskType.GeneralImageOcr,
            new VisionContext { MimeType = "image/tiff" });

        Assert.StartsWith("data:image/jpeg;base64,", observedDataUris[0], StringComparison.Ordinal);
        Assert.StartsWith("data:image/webp;base64,", observedDataUris[1], StringComparison.Ordinal);
        Assert.StartsWith("data:image/gif;base64,", observedDataUris[2], StringComparison.Ordinal);
        Assert.StartsWith("data:image/tiff;base64,", observedDataUris[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractAsync_SupportsContentPartsArrayAndTruncationWarning()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
        {
            string responseJson = """
                {
                  "model": "vlm-test",
                  "choices": [
                    {
                      "index": 0,
                      "message": {
                        "role": "assistant",
                        "content": [
                          { "type": "text", "text": "Part A. " },
                          { "type": "text", "text": "Part B." }
                        ]
                      },
                      "finish_reason": "length"
                    }
                  ]
                }
                """;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            });
        });

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, CreateTestOptions());

        VisionResult result = await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.ChartSummary);

        Assert.Equal("Part A. Part B.", result.Content);
        Assert.Single(result.Warnings);
        Assert.Contains("truncated", result.Warnings[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtractAsync_EnforcesMaxConcurrencyWithSemaphoreSlim()
    {
        using MockHttpMessageHandler handler = new(async (_, _, ct) =>
        {
            await Task.Delay(50, ct);
            return CreateSuccessResponse("done");
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.MaxConcurrency = 2;

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        Task<VisionResult>[] tasks = Enumerable.Range(0, 6)
            .Select(_ => extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr))
            .ToArray();

        VisionResult[] results = await Task.WhenAll(tasks);

        Assert.Equal(6, results.Length);
        Assert.All(results, static r => Assert.Equal("done", r.Content));
        Assert.Equal(6, handler.CallCount);
        Assert.InRange(handler.MaxObservedConcurrency, 1, 2);
        Assert.Equal(2, handler.MaxObservedConcurrency);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task ExtractAsync_RetriesOnTransientHttpStatusAndSucceeds(HttpStatusCode transientStatus)
    {
        int attempt = 0;
        using MockHttpMessageHandler handler = new((_, _, _) =>
        {
            int current = Interlocked.Increment(ref attempt);
            if (current <= 2)
            {
                return Task.FromResult(new HttpResponseMessage(transientStatus)
                {
                    Content = new StringContent("temporary overload", Encoding.UTF8, "text/plain"),
                });
            }

            return Task.FromResult(CreateSuccessResponse("recovered"));
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.MaxRetries = 2;
        options.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        VisionResult result = await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr);

        Assert.Equal("recovered", result.Content);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_RetriesOnNetworkHttpRequestExceptionAndSucceeds()
    {
        int attempt = 0;
        using MockHttpMessageHandler handler = new((_, _, _) =>
        {
            int current = Interlocked.Increment(ref attempt);
            if (current == 1)
            {
                throw new HttpRequestException("Connection reset by peer");
            }

            return Task.FromResult(CreateSuccessResponse("ok-after-network-glitch"));
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.MaxRetries = 2;
        options.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        VisionResult result = await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr);

        Assert.Equal("ok-after-network-glitch", result.Content);
        Assert.Equal(2, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ExtractAsync_DoesNotRetryNonTransientClientErrors(HttpStatusCode statusCode)
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("invalid request", Encoding.UTF8, "text/plain"),
            }));

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.MaxRetries = 2;
        options.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr));

        Assert.Equal(statusCode, ex.StatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_RetriesOnPerAttemptTimeoutAndThrowsTimeoutExceptionWhenExhausted()
    {
        using MockHttpMessageHandler handler = new(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return CreateSuccessResponse("too-late");
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.RequestTimeout = TimeSpan.FromMilliseconds(30);
        options.MaxRetries = 1;
        options.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        await Assert.ThrowsAsync<TimeoutException>(
            () => extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr));

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_DoesNotRetryWhenCallerCancels()
    {
        using CancellationTokenSource callerCts = new();
        using MockHttpMessageHandler handler = new(async (_, _, ct) =>
        {
            callerCts.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return CreateSuccessResponse("unreachable");
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.MaxRetries = 2;
        options.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr, cancellationToken: callerCts.Token));

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_AppliesCustomPromptsFromOptionsAndContext()
    {
        List<string> sentPrompts = [];
        using MockHttpMessageHandler handler = new((_, captured, _) =>
        {
            using JsonDocument doc = JsonDocument.Parse(captured.Body);
            string prompt = doc.RootElement
                .GetProperty("messages")[0]
                .GetProperty("content")[0]
                .GetProperty("text")
                .GetString()!;
            sentPrompts.Add(prompt);

            return Task.FromResult(CreateSuccessResponse("ok"));
        });

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.CustomPrompts[VisionTaskType.SlideDiagramDescribe] = "Options override slide prompt";

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.SlideDiagramDescribe);
        await extractor.ExtractAsync(
            SamplePngBytes,
            VisionTaskType.SlideDiagramDescribe,
            new VisionContext { CustomPrompt = "Context override slide prompt" });

        Assert.Equal("Options override slide prompt", sentPrompts[0]);
        Assert.Equal("Context override slide prompt", sentPrompts[1]);
    }

    [Fact]
    public async Task ExtractAsync_ThrowsOnEmptyImageBytesAndOmitsAuthorizationWhenApiKeyUnset()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(CreateSuccessResponse("ok")));

        using HttpClient httpClient = new(handler);
        OpenAiVisionOptions options = CreateTestOptions();
        options.ApiKey = null;

        using OpenAiCompatibleVisionExtractor extractor = new(httpClient, options);

        await Assert.ThrowsAsync<ArgumentException>(
            () => extractor.ExtractAsync(ReadOnlyMemory<byte>.Empty, VisionTaskType.GeneralImageOcr));

        await extractor.ExtractAsync(SamplePngBytes, VisionTaskType.GeneralImageOcr);
        CapturedHttpRequest captured = Assert.Single(handler.Requests);
        Assert.Null(captured.AuthorizationHeader);
    }

    private static OpenAiVisionOptions CreateTestOptions() =>
        new()
        {
            Endpoint = "http://localhost:8000/v1",
            Model = "test-vlm",
            MaxConcurrency = 2,
            TimeoutSeconds = 10,
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(1),
        };

    private static HttpResponseMessage CreateSuccessResponse(string content)
    {
        string json = JsonSerializer.Serialize(new
        {
            id = "chatcmpl-test",
            model = "test-vlm",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content,
                    },
                    finish_reason = "stop",
                },
            },
            usage = new
            {
                prompt_tokens = 10,
                completion_tokens = 5,
            },
        });

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }
}
