using System.Net;
using System.Text;
using System.Text.Json;

using Lectio.Rag.Abstractions;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class HttpRerankerTests
{
    [Theory]
    [InlineData("http://localhost:8001", null, "http://localhost:8001/v1/rerank")]
    [InlineData("http://localhost:8001/v1", null, "http://localhost:8001/v1/rerank")]
    [InlineData("http://localhost:8001/v1/rerank", null, "http://localhost:8001/v1/rerank")]
    [InlineData("http://localhost:8001", "/rerank", "http://localhost:8001/rerank")]
    [InlineData("https://api.cohere.com", "/v2/rerank", "https://api.cohere.com/v2/rerank")]
    public void ResolveRerankEndpoint_HandlesDefaultAndOverridePaths(string endpoint, string? overridePath, string expected)
    {
        Uri actual = HttpReranker.ResolveRerankEndpoint(endpoint, overridePath);
        Assert.Equal(expected, actual.ToString());
    }

    [Fact]
    public async Task RerankAsync_SupportsRelevanceScoreFormat_SortsDescending_AndAppliesTopNAndMinScore()
    {
        using MockHttpMessageHandler handler = new((_, req, _) =>
        {
            using JsonDocument doc = JsonDocument.Parse(req.Body);
            JsonElement root = doc.RootElement;
            Assert.Equal("BAAI/bge-reranker-v2-m3", root.GetProperty("model").GetString());
            Assert.Equal("quarterly revenue", root.GetProperty("query").GetString());
            Assert.Equal(3, root.GetProperty("documents").GetArrayLength());
            Assert.Equal(2, root.GetProperty("top_n").GetInt32());

            string json = JsonSerializer.Serialize(new
            {
                results = new[]
                {
                    new { index = 0, relevance_score = 0.25 },
                    new { index = 1, relevance_score = 0.92 },
                    new { index = 2, relevance_score = 0.78 },
                },
            });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        using HttpClient httpClient = new(handler);
        using HttpReranker reranker = new(httpClient, new HttpRerankerOptions
        {
            Endpoint = "http://localhost:8001/v1",
            ApiKey = "rerank-key",
        });

        RerankCandidate[] candidates =
        [
            new RerankCandidate { Id = "c0", Text = "Irrelevant intro" },
            new RerankCandidate { Id = "c1", Text = "Q3 revenue increased 20%" },
            new RerankCandidate { Id = "c2", Text = "Revenue forecast notes" },
        ];

        IReadOnlyList<RerankResult> results = await reranker.RerankAsync(
            "quarterly revenue",
            candidates,
            new RerankOptions { TopN = 2, MinScore = 0.5 });

        Assert.Equal(1, handler.CallCount);
        Assert.Equal("Bearer rerank-key", handler.Requests[0].AuthorizationHeader);
        Assert.Equal(2, results.Count);
        Assert.Equal("c1", results[0].Id);
        Assert.Equal(1, results[0].OriginalIndex);
        Assert.Equal(0.92, results[0].Score, precision: 5);
        Assert.Equal("c2", results[1].Id);
        Assert.Equal(2, results[1].OriginalIndex);
        Assert.Equal(0.78, results[1].Score, precision: 5);
    }

    [Theory]
    [InlineData("""{"results":[{"index":1,"score":0.88},{"index":0,"score":0.41}]}""")]
    [InlineData("""[{"index":1,"score":0.88},{"index":0,"score":0.41}]""")]
    public async Task RerankAsync_SupportsScoreFieldAndTopLevelArrayResponse(string responseJson)
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            }));

        using HttpClient httpClient = new(handler);
        using HttpReranker reranker = new(httpClient, new HttpRerankerOptions());

        RerankCandidate[] candidates =
        [
            new RerankCandidate { Id = "a", Text = "first" },
            new RerankCandidate { Id = "b", Text = "second" },
        ];

        IReadOnlyList<RerankResult> results = await reranker.RerankAsync("query", candidates);

        Assert.Equal(2, results.Count);
        Assert.Equal("b", results[0].Id);
        Assert.Equal(0.88, results[0].Score, precision: 5);
        Assert.Equal("a", results[1].Id);
    }

    [Fact]
    public async Task RerankAsync_Retries429And503_AndRespectsMaxConcurrency()
    {
        int callCounter = 0;
        using MockHttpMessageHandler handler = new(async (_, _, ct) =>
        {
            await Task.Delay(25, ct);
            int n = Interlocked.Increment(ref callCounter);
            if (n == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            if (n == 2)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            string json = """{"results":[{"index":0,"relevance_score":0.9}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        using HttpClient httpClient = new(handler);
        using HttpReranker reranker = new(httpClient, new HttpRerankerOptions
        {
            MaxConcurrency = 1,
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(5),
        });

        RerankCandidate[] candidates = [new RerankCandidate { Id = "x", Text = "sample" }];
        IReadOnlyList<RerankResult> results = await reranker.RerankAsync("q", candidates);

        Assert.Equal(3, handler.CallCount);
        Assert.Equal(1, handler.MaxObservedConcurrency);
        Assert.Single(results);
        Assert.Equal(0.9, results[0].Score, precision: 5);
    }

    [Fact]
    public async Task RerankAsync_FallbackEnabled_ReturnsOriginalOrderWithInitialScoreAndAppliesFilters()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("server down", Encoding.UTF8, "text/plain"),
            }));

        using HttpClient httpClient = new(handler);
        using HttpReranker reranker = new(httpClient, new HttpRerankerOptions
        {
            MaxRetries = 1,
            RetryBaseDelay = TimeSpan.FromMilliseconds(1),
            FallbackToOriginalOrderOnFailure = true,
        });

        RerankCandidate[] candidates =
        [
            new RerankCandidate { Id = "c0", Text = "doc 0", InitialScore = 0.85 },
            new RerankCandidate { Id = "c1", Text = "doc 1", InitialScore = 0.72 },
            new RerankCandidate { Id = "c2", Text = "doc 2", InitialScore = 0.40 },
        ];

        IReadOnlyList<RerankResult> results = await reranker.RerankAsync(
            "q",
            candidates,
            new RerankOptions { MinScore = 0.50, TopN = 1 });

        Assert.Equal(2, handler.CallCount);
        Assert.Single(results);
        Assert.Equal("c0", results[0].Id);
        Assert.Equal(0, results[0].OriginalIndex);
        Assert.Equal(0.85, results[0].Score, precision: 5);
    }

    [Fact]
    public async Task RerankAsync_FallbackDisabled_ThrowsHttpRequestException()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        using HttpClient httpClient = new(handler);
        using HttpReranker reranker = new(httpClient, new HttpRerankerOptions
        {
            MaxRetries = 0,
            FallbackToOriginalOrderOnFailure = false,
        });

        RerankCandidate[] candidates = [new RerankCandidate { Id = "c0", Text = "doc 0", InitialScore = 0.8 }];

        await Assert.ThrowsAsync<HttpRequestException>(() => reranker.RerankAsync("q", candidates));
    }
}
