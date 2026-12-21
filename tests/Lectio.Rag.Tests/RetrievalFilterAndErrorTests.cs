using System.Linq.Expressions;
using System.Net;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class RetrievalFilterAndErrorTests
{
    private readonly HookedVectorStore _vectors = new();
    private CallbackEmbeddingGenerator _embedder = new((_, options, _) =>
    {
        Assert.Null(options);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("DocumentId", "d1,d3", "d1:0,d3:2")]
    [InlineData("filename", "f1,f2", "d1:0,d2:1")]
    [InlineData("SheetName", "s2,s3", "d2:1,d3:2")]
    [InlineData("PageNumber", "1,3,x", "d1:0,d3:2")]
    [InlineData("ChunkIndex", "0,2", "d1:0,d3:2")]
    [InlineData("ChunkIndex", "2,2", "d3:2")]
    [InlineData("category", "hr,legal", "d1:0,d2:1")]
    public async Task AnyOfFilters_MatchAnyListedValue(string key, string values, string expected)
    {
        await SeedAsync();

        RetrievalResult result = await RetrieveAsync(anyOf: new() { [key] = values.Split(',') });

        Assert.Equal(expected.Split(','), result.Hits.Select(static h => h.ChunkId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnyOfFilters_CombineWithOtherFiltersUsingAnd()
    {
        await SeedAsync();

        RetrievalResult result = await RetrieveAsync(
            filters: new() { ["category"] = "hr" },
            anyOf: new() { ["DocumentId"] = ["d1", "d2"], ["PageNumber"] = ["1", "2"] });

        Assert.Equal("d1:0", Assert.Single(result.Hits).ChunkId);
    }

    [Fact]
    public async Task MultipleValues_ArePushedDownAsEnumerableContains()
    {
        await SeedAsync();

        await RetrieveAsync(anyOf: new() { ["PageNumber"] = ["1", "2"] }, knowledgeBaseId: null);

        MethodCallExpression call = Assert.IsAssignableFrom<MethodCallExpression>(Assert.Single(_vectors.SearchFilters)!.Body);
        Assert.Equal(typeof(Enumerable), call.Method.DeclaringType);
        Assert.Equal(nameof(Enumerable.Contains), call.Method.Name);
        Assert.Equal([1, 2], Assert.IsType<int?[]>(Assert.IsType<ConstantExpression>(call.Arguments[0]).Value));
    }

    [Theory]
    [InlineData("DocumentId", "")]
    [InlineData("category", "")]
    [InlineData("PageNumber", "x,y")]
    [InlineData("ChunkIndex", "x")]
    public async Task UnmatchableAnyOfFilters_ReturnEmptyWithoutCallingServices(string key, string values)
    {
        await SeedAsync();

        RetrievalResult result = await RetrieveAsync(
            anyOf: new() { [key] = values.Split(',', StringSplitOptions.RemoveEmptyEntries) });

        Assert.Empty(result.Hits);
        Assert.Equal(0, _embedder.CallCount);
        Assert.Empty(_vectors.SearchFilters);
    }

    [Theory]
    [InlineData("PageNumber")]
    [InlineData("SlideNumber")]
    [InlineData("ChunkIndex")]
    public async Task UnparsableSingleValueFilter_ReturnsEmptyWithoutSearching(string key)
    {
        await SeedAsync();

        Assert.Empty((await RetrieveAsync(filters: new() { [key] = "abc" })).Hits);
        Assert.Empty(_vectors.SearchFilters);
    }

    [Fact]
    public async Task Errors_CarryEmbeddingOrSearchingStage()
    {
        await SeedAsync();
        _vectors.OnCall = static op =>
        {
            if (op == "search")
            {
                throw new VectorStoreException("x", new HttpRequestException("down"));
            }
        };
        LectioException search = await Assert.ThrowsAsync<LectioException>(() => RetrieveAsync());
        Assert.Equal((LectioErrorCodes.VectorStoreUnavailable, LectioStage.Searching), (search.Code, search.Stage!.Value));

        _embedder = new((_, _, _) => Task.FromException(new HttpRequestException("", null, HttpStatusCode.Unauthorized)));
        LectioException embedding = await Assert.ThrowsAsync<LectioException>(() => RetrieveAsync());
        Assert.Equal((LectioErrorCodes.EmbeddingFailed, LectioStage.Embedding), (embedding.Code, embedding.Stage!.Value));
    }

    [Fact]
    public async Task RerankerExceptions_AreNotWrapped()
    {
        await SeedAsync();
        InvalidOperationException failure = new("reranker");

        Assert.Same(failure, await Record.ExceptionAsync(
            () => RetrieveAsync(reranker: new FakeReranker((_, _, _) => throw failure))));
    }

    [Fact]
    public async Task EmbeddingProperties_AreForwarded()
    {
        await SeedAsync();
        object? user = null;
        _embedder = new((_, options, _) =>
        {
            user = options!.AdditionalProperties!["user"];
            return Task.CompletedTask;
        });

        await RetrieveAsync(properties: new Dictionary<string, object?> { ["user"] = "u1" });

        Assert.Equal("u1", user);
    }

    private Task<RetrievalResult> RetrieveAsync(
        Dictionary<string, string>? filters = null,
        Dictionary<string, IReadOnlyList<string>>? anyOf = null,
        string? knowledgeBaseId = "kb",
        IReranker? reranker = null,
        IReadOnlyDictionary<string, object?>? properties = null) =>
        new LectioRetrievalPipeline(
            _embedder,
            _vectors,
            reranker,
            new LectioVectorStoreOptions { CollectionName = "chunks" }).RetrieveAsync(new RetrievalRequest
            {
                Query = "q",
                KnowledgeBaseId = knowledgeBaseId,
                Filters = filters,
                AnyOfFilters = anyOf,
                EmbeddingProperties = properties,
            });

    private Task SeedAsync()
    {
        string[] categories = ["hr", "legal", "it"];
        return _vectors
            .GetCollection<string, LectioVectorRecord>("chunks", LectioVectorRecord.CreateCollectionDefinition(2))
            .UpsertAsync(Enumerable.Range(0, 3).Select(i => new LectioVectorRecord
            {
                Id = $"d{i + 1}:{i}",
                DocumentId = $"d{i + 1}",
                KnowledgeBaseId = "kb",
                FileName = $"f{i + 1}",
                SheetName = $"s{i + 1}",
                PageNumber = i + 1,
                ChunkIndex = i,
                MetadataJson = $$"""{"category":"{{categories[i]}}"}""",
                Vector = new[] { 1f, 0f },
            }));
    }
}
