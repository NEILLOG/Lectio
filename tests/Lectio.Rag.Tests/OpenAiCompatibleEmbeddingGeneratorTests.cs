using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.AI;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class OpenAiCompatibleEmbeddingGeneratorTests
{
    [Theory]
    [InlineData("http://localhost:8000", "http://localhost:8000/v1/embeddings")]
    [InlineData("http://localhost:8000/", "http://localhost:8000/v1/embeddings")]
    [InlineData("http://localhost:8000/v1", "http://localhost:8000/v1/embeddings")]
    [InlineData("http://localhost:8000/v1/", "http://localhost:8000/v1/embeddings")]
    [InlineData("http://localhost:8000/v1/embeddings", "http://localhost:8000/v1/embeddings")]
    [InlineData("https://my-res.openai.azure.com/openai/deployments/text-emb/embeddings?api-version=2024-02-01", "https://my-res.openai.azure.com/openai/deployments/text-emb/embeddings?api-version=2024-02-01")]
    [InlineData("https://my-res.openai.azure.com/openai/deployments/text-emb?api-version=2024-02-01", "https://my-res.openai.azure.com/openai/deployments/text-emb/embeddings?api-version=2024-02-01")]
    public void ResolveEmbeddingsEndpoint_NormalizesPathsWithoutDuplicates(string input, string expected)
    {
        Uri actual = OpenAiCompatibleEmbeddingGenerator.ResolveEmbeddingsEndpoint(input);
        Assert.Equal(expected, actual.ToString());
    }

    [Fact]
    public async Task GenerateAsync_SplitsBatches_AggregatesUsage_AndPreservesOrder()
    {
        using MockHttpMessageHandler handler = new((_, req, _) =>
        {
            using JsonDocument requestDoc = JsonDocument.Parse(req.Body);
            JsonElement root = requestDoc.RootElement;
            Assert.Equal("text-embedding-3-small", root.GetProperty("model").GetString());
            Assert.Equal(3, root.GetProperty("dimensions").GetInt32());

            List<string> batchInputs = [];
            foreach (JsonElement item in root.GetProperty("input").EnumerateArray())
            {
                batchInputs.Add(item.GetString()!);
            }

            // Deliberately emit items in reverse index order to verify index-based reordering
            List<object> dataItems = [];
            for (int i = batchInputs.Count - 1; i >= 0; i--)
            {
                float marker = float.Parse(batchInputs[i].Split('-')[1]);
                dataItems.Add(new
                {
                    index = i,
                    embedding = new[] { marker, marker + 0.1f, marker + 0.2f },
                });
            }

            string responseJson = JsonSerializer.Serialize(new
            {
                model = "text-embedding-3-small",
                data = dataItems,
                usage = new
                {
                    prompt_tokens = batchInputs.Count * 10,
                    total_tokens = batchInputs.Count * 10,
                },
            });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            });
        });

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions
        {
            Endpoint = "http://localhost:8000/v1",
            ApiKey = "test-key",
            Model = "text-embedding-3-small",
            Dimensions = 3,
            BatchSize = 2,
            MaxConcurrency = 2,
        });

        string[] inputs = ["item-1", "item-2", "item-3", "item-4", "item-5"];
        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(inputs);

        Assert.Equal(3, handler.CallCount);
        Assert.All(handler.Requests, r => Assert.Equal("Bearer test-key", r.AuthorizationHeader));
        Assert.Equal(5, result.Count);

        for (int i = 0; i < inputs.Length; i++)
        {
            Assert.Equal(i + 1f, result[i].Vector.Span[0]);
            Assert.Equal("text-embedding-3-small", result[i].ModelId);
        }

        Assert.NotNull(result.Usage);
        Assert.Equal(50, result.Usage!.InputTokenCount);
        Assert.Equal(50, result.Usage.TotalTokenCount);

        EmbeddingGeneratorMetadata? metadata = generator.GetService<EmbeddingGeneratorMetadata>();
        Assert.NotNull(metadata);
        Assert.Equal("openai-compatible", metadata!.ProviderName);
        Assert.Equal("text-embedding-3-small", metadata.DefaultModelId);
        Assert.Equal(3, metadata.DefaultModelDimensions);
    }

    [Fact]
    public async Task GenerateAsync_EnforcesMaxConcurrencyLimit()
    {
        using MockHttpMessageHandler handler = new(async (_, req, ct) =>
        {
            await Task.Delay(40, ct);
            using JsonDocument doc = JsonDocument.Parse(req.Body);
            int count = doc.RootElement.GetProperty("input").GetArrayLength();
            object[] data = Enumerable.Range(0, count)
                .Select(i => (object)new { index = i, embedding = new[] { 1.0f, 0.0f } })
                .ToArray();

            string json = JsonSerializer.Serialize(new { data });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions
        {
            Endpoint = "http://localhost:8000",
            Model = "bge-m3",
            BatchSize = 1,
            MaxConcurrency = 2,
        });

        Task<GeneratedEmbeddings<Embedding<float>>>[] calls = Enumerable.Range(0, 8)
            .Select(i => generator.GenerateAsync([$"doc-{i}"]))
            .ToArray();

        await Task.WhenAll(calls);

        Assert.Equal(8, handler.CallCount);
        Assert.InRange(handler.MaxObservedConcurrency, 1, 2);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task GenerateAsync_RetriesTransientErrorsAndSucceeds(HttpStatusCode transientStatus)
    {
        int attempt = 0;
        using MockHttpMessageHandler handler = new((_, _, _) =>
        {
            int current = Interlocked.Increment(ref attempt);
            if (current <= 2)
            {
                return Task.FromResult(new HttpResponseMessage(transientStatus)
                {
                    Content = new StringContent("{\"error\":\"busy\"}", Encoding.UTF8, "application/json"),
                });
            }

            string json = JsonSerializer.Serialize(new
            {
                data = new[] { new { index = 0, embedding = new[] { 0.5f, 0.5f } } },
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions
        {
            Endpoint = "http://localhost:8000/v1",
            Model = "bge-m3",
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(5),
        });

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["hello"]);

        Assert.Equal(3, handler.CallCount);
        Assert.Single(result);
        Assert.Equal([0.5f, 0.5f], result[0].Vector.ToArray());
    }

    [Fact]
    public async Task GenerateAsync_NonTransient400_DoesNotRetry()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":\"invalid model\"}", Encoding.UTF8, "application/json"),
            }));

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions
        {
            Endpoint = "http://localhost:8000/v1",
            Model = "bad-model",
            MaxRetries = 3,
            RetryBaseDelay = TimeSpan.FromMilliseconds(5),
        });

        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => generator.GenerateAsync(["hello"]));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_EmptyInput_ReturnsEmptyWithoutHttpCall()
    {
        using MockHttpMessageHandler handler = new((_, _, _) =>
            throw new InvalidOperationException("Should not be called."));

        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions());

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync([]);

        Assert.Empty(result);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_WithoutAdditionalProperties_KeepsRequestBodyUnchanged()
    {
        const string text = "caf\u00e9 <\u4e2d>";
        string expected = JsonSerializer.Serialize(new { model = "m", input = new[] { text }, dimensions = 2 });
        string expectedWithoutDimensions = JsonSerializer.Serialize(new { model = "m", input = new[] { text } });

        Assert.Equal(expected, await CaptureBodyAsync(text, dimensions: 2, options: null));
        Assert.Equal(expected, await CaptureBodyAsync(text, dimensions: 2, new EmbeddingGenerationOptions { AdditionalProperties = [] }));
        Assert.Equal(expectedWithoutDimensions, await CaptureBodyAsync(text, dimensions: null, options: null));
    }

    [Fact]
    public async Task GenerateAsync_MergesAdditionalPropertiesIntoTopLevel()
    {
        string body = await CaptureBodyAsync("a", dimensions: null, new EmbeddingGenerationOptions
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["user"] = "u1",
                ["metadata"] = new Dictionary<string, object?>
                {
                    ["tags"] = new[] { "x", "y" },
                    ["nested"] = new Dictionary<string, object?> { ["n"] = 1, ["none"] = null },
                },
            },
        });

        using JsonDocument doc = JsonDocument.Parse(body);
        Assert.Equal("m", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal("u1", doc.RootElement.GetProperty("user").GetString());
        Assert.Equal(
            """{"tags":["x","y"],"nested":{"n":1,"none":null}}""",
            doc.RootElement.GetProperty("metadata").GetRawText());
    }

    [Theory]
    [InlineData("model")]
    [InlineData("Input")]
    [InlineData("dimensions")]
    [InlineData("encoding_format")]
    public async Task GenerateAsync_ReservedAdditionalProperty_Throws(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CaptureBodyAsync("a", dimensions: null, new EmbeddingGenerationOptions
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { [name] = "x" },
        }));
    }

    private static async Task<string> CaptureBodyAsync(string input, int? dimensions, EmbeddingGenerationOptions? options)
    {
        using MockHttpMessageHandler handler = new((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":[{"index":0,"embedding":[1,0]}]}""", Encoding.UTF8, "application/json"),
        }));
        using HttpClient httpClient = new(handler);
        using OpenAiCompatibleEmbeddingGenerator generator = new(httpClient, new OpenAiEmbeddingOptions
        {
            Model = "m",
            Dimensions = dimensions,
        });

        await generator.GenerateAsync([input], options);
        return Assert.Single(handler.Requests).Body;
    }
}
