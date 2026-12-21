using System.Net;
using System.Net.Sockets;

using Grpc.Core;

using Lectio.Abstractions;
using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag.Milvus.Tests;

public sealed class LectioMilvusVectorStoreTests
{
    private static readonly float[] Query = [1f, 0f];

    private static VectorStoreCollection<string, LectioVectorRecord> Collection(
        FakeMilvusGateway gateway, Action<MilvusVectorStoreOptions>? configure = null, int dimensions = 2, string? distance = null, string? index = null)
    {
        MilvusVectorStoreOptions options = new() { Host = "localhost" };
        configure?.Invoke(options);
        return new LectioMilvusVectorStore(options, () => gateway).GetCollection<string, LectioVectorRecord>(
            "chunks", LectioVectorRecord.CreateCollectionDefinition(dimensions, distance, index));
    }

    private static LectioVectorRecord Record(string id) => MilvusRecordMapperTests.Full(id);

    private static MilvusSearchPage Page(params (string Id, float Score)[] hits)
    {
        LectioVectorRecord[] records = hits.Select(h => Record(h.Id)).ToArray();
        return new MilvusSearchPage(
            hits.Select(h => h.Id).ToArray(), hits.Select(h => h.Score).ToArray(), MilvusRecordMapper.ToFieldData(records));
    }

    private static string[] Ids(IReadOnlyList<FieldData> fields) =>
        ((FieldData<string?>)fields.Single(f => f.FieldName == "Id")).Data.Select(v => v!).ToArray();

    [Fact]
    public async Task EnsureCreatesIndexesAndLoadsNewCollection()
    {
        FakeMilvusGateway gateway = new() { Exists = false, Loaded = false };

        await Collection(gateway).EnsureCollectionExistsAsync();

        Assert.Equal(["has", "create", "describe-index", "create-index", "progress", "load", "progress"], gateway.Calls);
        Assert.Equal(IndexType.Hnsw, gateway.CreatedIndex!.Value.Index);
        Assert.Equal(SimilarityMetricType.Cosine, gateway.CreatedIndex.Value.Metric);
        Assert.Equal("16", gateway.CreatedIndex.Value.Parameters["M"]);
        Assert.Equal("200", gateway.CreatedIndex.Value.Parameters["efConstruction"]);
    }

    [Fact]
    public async Task EnsureCompletesHalfCreatedCollectionAndLeavesReadyOneAlone()
    {
        CollectionSchema schema = MilvusRecordMapper.CreateSchema(2, new MilvusVectorStoreOptions { Host = "h" });
        FakeMilvusGateway half = new() { Schema = schema, Loaded = false };
        await Collection(half).EnsureCollectionExistsAsync();
        Assert.Contains("create-index", half.Calls);
        Assert.Contains("load", half.Calls);

        FakeMilvusGateway ready = new() { Schema = schema, Index = new() { ["metric_type"] = "COSINE" } };
        await Collection(ready).EnsureCollectionExistsAsync();
        Assert.Equal(["has", "describe", "describe-index", "progress"], ready.Calls);
    }

    [Fact]
    public async Task EnsureRejectsDimensionOrMetricMismatch()
    {
        FakeMilvusGateway gateway = new()
        {
            Schema = MilvusRecordMapper.CreateSchema(3, new MilvusVectorStoreOptions { Host = "h" }),
            Index = new() { ["metric_type"] = "L2" },
        };

        LectioException dimension = await Assert.ThrowsAsync<LectioException>(() => Collection(gateway).EnsureCollectionExistsAsync());
        LectioException metric = await Assert.ThrowsAsync<LectioException>(() => Collection(gateway, dimensions: 3).EnsureCollectionExistsAsync());

        Assert.Equal(LectioErrorCodes.VectorStoreFailed, dimension.Code);
        Assert.Contains("dimension is 3, expected 2", dimension.Message);
        Assert.Equal(LectioErrorCodes.VectorStoreFailed, metric.Code);
        Assert.Contains("L2", metric.Message);
    }

    [Fact]
    public async Task DefinitionOverridesDefaultDistanceAndIndex()
    {
        FakeMilvusGateway gateway = new() { Exists = false };
        await Collection(gateway, distance: DistanceFunction.DotProductSimilarity, index: IndexKind.Flat).EnsureCollectionExistsAsync();

        Assert.Equal(IndexType.Flat, gateway.CreatedIndex!.Value.Index);
        Assert.Equal(SimilarityMetricType.Ip, gateway.CreatedIndex.Value.Metric);
        Assert.Empty(gateway.CreatedIndex.Value.Parameters);
        Assert.Throws<NotSupportedException>(() => Collection(gateway, distance: DistanceFunction.HammingDistance));
        Assert.Throws<NotSupportedException>(() => Collection(gateway, index: IndexKind.Dynamic));
    }

    [Fact]
    public async Task UpsertSplitsBatchesAndKeepsLastDuplicate()
    {
        FakeMilvusGateway gateway = new();
        LectioVectorRecord latest = Record("a");
        latest.Content = "latest";

        await Collection(gateway, o => o.BatchSize = 2).UpsertAsync([Record("a"), Record("b"), Record("c"), latest]);

        Assert.Equal([["b", "c"], ["a"]], gateway.Upserts.Select(Ids));
        Assert.Equal("latest", ((FieldData<string?>)gateway.Upserts[1].Single(f => f.FieldName == "Content")).Data[0]);
    }

    [Fact]
    public async Task UpsertSplitsByPayloadSize()
    {
        FakeMilvusGateway gateway = new();
        LectioVectorRecord[] records = Enumerable.Range(0, 400).Select(i =>
        {
            LectioVectorRecord record = Record($"r{i}");
            record.Vector = new float[32_768];
            return record;
        }).ToArray();

        await Collection(gateway, dimensions: 32_768).UpsertAsync(records);

        Assert.Equal(2, gateway.Upserts.Count);
        Assert.Equal(400, gateway.Upserts.Sum(u => Ids(u).Length));
    }

    [Fact]
    public async Task UpsertWritesNothingWhenAnyRecordIsInvalid()
    {
        FakeMilvusGateway gateway = new();
        LectioVectorRecord bad = Record("b");
        bad.Vector = new float[] { 1f };

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => Collection(gateway, o => o.BatchSize = 1).UpsertAsync([Record("a"), bad]));

        Assert.Equal(LectioErrorCodes.VectorStoreFailed, ex.Code);
        Assert.Equal(LectioStage.Indexing, ex.Stage);
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public async Task DeleteBatchesDistinctKeysAndIgnoresMissingCollection()
    {
        FakeMilvusGateway gateway = new();
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(gateway, o => o.BatchSize = 2, dimensions: 1536);

        await collection.DeleteAsync(["a", "b", "a", "c\""]);
        Assert.Equal(["Id in [\"a\", \"b\"]", "Id in [\"c\\\"\"]"], gateway.DeleteExpressions);

        gateway.OnCall = (_, _) => throw new MilvusException(MilvusErrorCode.CollectionNotFound, "gone");
        await collection.DeleteAsync("a");
        await collection.DeleteAsync(Array.Empty<string>());
    }

    [Fact]
    public async Task GetByKeysPreservesRequestedOrderAndSkipsMissing()
    {
        FakeMilvusGateway gateway = new() { QueryResult = MilvusRecordMapper.ToFieldData([Record("a"), Record("b")]) };

        List<LectioVectorRecord> records = await Collection(gateway).GetAsync(["b", "missing", "a"]).ToListAsync();

        Assert.Equal(["b", "a"], records.Select(r => r.Id));
        Assert.True(records[0].Vector.IsEmpty);
        QueryParameters parameters = gateway.Queries.Single().Parameters;
        Assert.Equal(3, parameters.Limit);
        Assert.Equal(ConsistencyLevel.Strong, parameters.ConsistencyLevel);
        Assert.DoesNotContain("Vector", parameters.OutputFields);

        gateway.QueryResult = [];
        Assert.Null(await Collection(gateway).GetAsync("missing"));
    }

    [Fact]
    public async Task FilteredGetPassesWindowAndRejectsUnsupportedOptions()
    {
        FakeMilvusGateway gateway = new();
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(gateway);

        await collection.GetAsync(r => r.KnowledgeBaseId == "kb", 10, new() { Skip = 5, IncludeVectors = true }).ToListAsync();
        await collection.GetAsync(_ => true, 1).ToListAsync();
        await collection.GetAsync(_ => false, 1).ToListAsync();

        Assert.Equal(2, gateway.Queries.Count);
        Assert.Equal("KnowledgeBaseId == \"kb\"", gateway.Queries[0].Expression);
        Assert.Equal(5, gateway.Queries[0].Parameters.Offset);
        Assert.Contains("Vector", gateway.Queries[0].Parameters.OutputFields);
        Assert.Equal("Id != \"\"", gateway.Queries[1].Expression);
        Assert.Throws<NotSupportedException>(() => { collection.GetAsync(_ => true, 1, new() { OrderBy = o => o.Ascending(r => r.Id) }); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { collection.GetAsync(_ => true, 16_384, new() { Skip = 1 }); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { collection.GetAsync(_ => true, 0); });
    }

    [Fact]
    public async Task SearchBuildsRequestAndRaisesEfToCandidateCount()
    {
        FakeMilvusGateway gateway = new() { SearchResult = Page(("a", 0.9f), ("b", 0.4f)) };
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(gateway);

        List<VectorSearchResult<LectioVectorRecord>> results = await collection.SearchAsync(
            Query, 100, new() { Skip = 20, Filter = r => r.KnowledgeBaseId == "kb", ScoreThreshold = 0.5 }).ToListAsync();

        VectorSearchResult<LectioVectorRecord> hit = Assert.Single(results);
        Assert.Equal("a", hit.Record.Id);
        Assert.Equal(0.9, hit.Score!.Value, 5);
        (string? expression, int limit, SimilarityMetricType metric, SearchParameters parameters) = gateway.Searches.Single();
        Assert.Equal("KnowledgeBaseId == \"kb\"", expression);
        Assert.Equal(100, limit);
        Assert.Equal(20, parameters.Offset);
        Assert.Equal(SimilarityMetricType.Cosine, metric);
        Assert.Equal("120", parameters.ExtraParameters["ef"]);
        Assert.Equal(ConsistencyLevel.Strong, parameters.ConsistencyLevel);
        Assert.DoesNotContain("Vector", parameters.OutputFields);

        await collection.SearchAsync(new ReadOnlyMemory<float>(Query), 5).ToListAsync();
        Assert.Equal("64", gateway.Searches[1].Parameters.ExtraParameters["ef"]);
        Assert.Null(gateway.Searches[1].Expression);
    }

    [Fact]
    public async Task SearchReturnsEmptyWithoutServerCallWhenFilterMatchesNothing()
    {
        FakeMilvusGateway gateway = new();
        string[] none = [];

        Assert.Empty(await Collection(gateway).SearchAsync(Query, 5, new() { Filter = r => none.Contains(r.DocumentId) }).ToListAsync());
        Assert.Empty(gateway.Calls);
        Assert.Empty(await Collection(gateway).SearchAsync(Query, 5).ToListAsync());
    }

    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity, 0.75f, 0.75)]
    [InlineData(DistanceFunction.CosineDistance, 0.75f, 0.25)]
    [InlineData(DistanceFunction.DotProductSimilarity, 3f, 3)]
    [InlineData(DistanceFunction.NegativeDotProductSimilarity, 3f, -3)]
    [InlineData(DistanceFunction.EuclideanSquaredDistance, 9f, 9)]
    [InlineData(DistanceFunction.EuclideanDistance, 9f, 3)]
    public async Task ScoresFollowTheConfiguredDistanceFunction(string distance, float raw, double expected)
    {
        FakeMilvusGateway gateway = new() { SearchResult = Page(("a", raw)) };
        VectorSearchResult<LectioVectorRecord> hit = await Collection(gateway, distance: distance).SearchAsync(Query, 1).SingleAsync();
        Assert.Equal(expected, hit.Score!.Value, 5);
    }

    [Fact]
    public async Task DistanceThresholdKeepsSmallerScores()
    {
        FakeMilvusGateway gateway = new() { SearchResult = Page(("near", 1f), ("far", 25f)) };
        List<VectorSearchResult<LectioVectorRecord>> results = await Collection(gateway, distance: DistanceFunction.EuclideanDistance)
            .SearchAsync(Query, 5, new() { ScoreThreshold = 2 }).ToListAsync();
        Assert.Equal("near", Assert.Single(results).Record.Id);
    }

    [Fact]
    public void SearchValidatesInput()
    {
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(new FakeMilvusGateway());

        LectioException ex = Assert.Throws<LectioException>(() => { collection.SearchAsync(new float[] { 1f }, 5); });
        Assert.Equal(LectioStage.Searching, ex.Stage);
        Assert.Throws<NotSupportedException>(() => { collection.SearchAsync("text", 5); });
        Assert.Throws<NotSupportedException>(() => { collection.SearchAsync(Query, 5, new() { VectorProperty = r => r.Content }); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { collection.SearchAsync(Query, 16_385); });
    }

    [Fact]
    public async Task ReadsLoadAReleasedCollectionOnce()
    {
        FakeMilvusGateway gateway = new() { Loaded = false, SearchResult = Page(("a", 1f)) };
        Assert.Single(await Collection(gateway).SearchAsync(Query, 1).ToListAsync());
        Assert.Equal(["describe", "search", "progress", "load", "progress", "search"], gateway.Calls);
    }

    [Fact]
    public async Task LegacyCollectionWithoutSectionIndexIsWrittenAndReadWithoutIt()
    {
        LectioVectorRecord stored = Record("a");
        stored.SectionIndex = null;
        FakeMilvusGateway gateway = new()
        {
            Schema = MilvusRecordMapperTests.LegacySchema(2),
            Index = new() { ["index_type"] = "HNSW", ["metric_type"] = "COSINE" },
            SearchResult = new MilvusSearchPage(["a"], [1f], MilvusRecordMapper.ToFieldData([stored], includeOptional: false)),
            QueryResult = MilvusRecordMapper.ToFieldData([stored], includeOptional: false),
        };
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(gateway);

        await collection.UpsertAsync([Record("a"), Record("b")]);
        Assert.DoesNotContain(Assert.Single(gateway.Upserts), f => f.FieldName == MilvusRecordMapper.SectionIndexField);

        VectorSearchResult<LectioVectorRecord> hit = Assert.Single(await collection.SearchAsync(Query, 1).ToListAsync());
        Assert.Null(hit.Record.SectionIndex);
        Assert.DoesNotContain(MilvusRecordMapper.SectionIndexField, gateway.Searches.Single().Parameters.OutputFields);

        Assert.Null((await collection.GetAsync("a"))!.SectionIndex);
        Assert.DoesNotContain(MilvusRecordMapper.SectionIndexField, gateway.Queries.Single().Parameters.OutputFields);

        // The layout is looked up once per store and collection, not per operation.
        Assert.Single(gateway.Calls, c => c == "describe");
    }

    [Fact]
    public async Task NewCollectionStoresAndReturnsSectionIndex()
    {
        FakeMilvusGateway gateway = new() { Exists = false };
        VectorStoreCollection<string, LectioVectorRecord> collection = Collection(gateway);
        await collection.EnsureCollectionExistsAsync();
        Assert.Contains(gateway.Schema!.Fields, f => f.Name == MilvusRecordMapper.SectionIndexField);

        await collection.UpsertAsync(Record("a"));
        FieldData<int> written = (FieldData<int>)Assert.Single(gateway.Upserts).Single(f => f.FieldName == MilvusRecordMapper.SectionIndexField);
        Assert.Equal([7], written.Data);

        gateway.SearchResult = Page(("a", 1f));
        Assert.Equal(7, Assert.Single(await collection.SearchAsync(Query, 1).ToListAsync()).Record.SectionIndex);
        Assert.Contains(MilvusRecordMapper.SectionIndexField, gateway.Searches.Single().Parameters.OutputFields);
        Assert.DoesNotContain("describe", gateway.Calls);
    }

    [Fact]
    public async Task ObsoleteFilterIsRejectedInsteadOfIgnored()
    {
        FakeMilvusGateway gateway = new();
#pragma warning disable CS0618 // The obsolete member is what is under test.
        VectorSearchOptions<LectioVectorRecord> options = new() { OldFilter = new VectorSearchFilter() };
#pragma warning restore CS0618

        await Assert.ThrowsAsync<NotSupportedException>(async () => await Collection(gateway).SearchAsync(Query, 1, options).ToListAsync());
        Assert.Empty(gateway.Calls);
    }

    public static TheoryData<Exception, string, bool> ServerFailures => new()
    {
        { new RpcException(new Status(StatusCode.Unavailable, "down")), LectioErrorCodes.VectorStoreUnavailable, true },
        { new RpcException(new Status(StatusCode.DeadlineExceeded, "slow")), LectioErrorCodes.VectorStoreUnavailable, true },
        { new MilvusException(MilvusErrorCode.RateLimit, "busy"), LectioErrorCodes.VectorStoreUnavailable, true },
        { new MilvusException((MilvusErrorCode)2, "unavailable"), LectioErrorCodes.VectorStoreUnavailable, true },
        { new RpcException(new Status(StatusCode.Unauthenticated, "secret-reason")), LectioErrorCodes.VectorStoreFailed, false },
        { new MilvusException((MilvusErrorCode)1100, "secret-reason"), LectioErrorCodes.VectorStoreFailed, false },
        { new MilvusException(MilvusErrorCode.ForceDeny, "secret-reason"), LectioErrorCodes.VectorStoreFailed, false },
    };

    [Theory]
    [MemberData(nameof(ServerFailures), DisableDiscoveryEnumeration = true)]
    public async Task ServerFailuresAreMappedPerStage(Exception failure, string code, bool transient)
    {
        VectorStoreCollection<string, LectioVectorRecord> collection =
            Collection(new FakeMilvusGateway { OnCall = (_, _) => Task.FromException(failure) });

        (LectioStage Stage, Func<Task> Action)[] operations =
        [
            (LectioStage.Indexing, () => collection.UpsertAsync(Record("a"))),
            (LectioStage.Deleting, () => collection.DeleteAsync("a")),
            (LectioStage.Deleting, () => collection.EnsureCollectionDeletedAsync()),
            (LectioStage.Searching, async () => await collection.SearchAsync(Query, 1).ToListAsync()),
        ];

        foreach ((LectioStage stage, Func<Task> action) in operations)
        {
            LectioException ex = await Assert.ThrowsAsync<LectioException>(action);
            Assert.Equal(code, ex.Code);
            Assert.Equal(transient, ex.IsTransient);
            Assert.Equal(stage, ex.Stage);
            Assert.Same(failure, ex.InnerException);
            Assert.DoesNotContain("secret-reason", ex.Message);
        }
    }

    [Fact]
    public async Task CallerCancellationIsNotWrappedButTimeoutIs()
    {
        FakeMilvusGateway gateway = new() { OnCall = (_, token) => Task.Delay(Timeout.Infinite, token) };
        using CancellationTokenSource source = new();
        Task canceled = Collection(gateway).DeleteAsync("a", source.Token);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => Collection(gateway, o => o.RequestTimeout = TimeSpan.FromMilliseconds(20)).DeleteAsync("a"));
        Assert.Equal(LectioErrorCodes.VectorStoreUnavailable, ex.Code);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task RealClientConnectsLazilyAndReportsUnreachableServer()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using LectioMilvusVectorStore store = new(new MilvusVectorStoreOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Username = "user",
            Password = "p4ssw0rd",
        });

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => store.CollectionExistsAsync("chunks"));

        Assert.Equal(LectioErrorCodes.VectorStoreUnavailable, ex.Code);
        Assert.True(ex.IsTransient);
        Assert.DoesNotContain("p4ssw0rd", ex.ToString());
    }

    [Fact]
    public async Task StoreRejectsUnsupportedShapesAndNames()
    {
        FakeMilvusGateway gateway = new();
        LectioMilvusVectorStore store = new(new MilvusVectorStoreOptions { Host = "localhost", Database = "db" }, () => gateway);

        Assert.Throws<NotSupportedException>(() => store.GetCollection<Guid, LectioVectorRecord>("a"));
        Assert.Throws<NotSupportedException>(() => store.GetDynamicCollection("a", new VectorStoreCollectionDefinition { Properties = [] }));
        Assert.Throws<NotSupportedException>(() => store.GetCollection<string, LectioVectorRecord>(
            "a", new VectorStoreCollectionDefinition { Properties = [new VectorStoreDataProperty("Other", typeof(string))] }));
        foreach (string name in new[] { "1a", "a-b", "中文", "a b", new string('a', 256) })
        {
            Assert.Throws<ArgumentException>(() => store.GetCollection<string, LectioVectorRecord>(name));
        }

        Assert.Equal(["a", "b"], await store.ListCollectionNamesAsync().ToListAsync());
        Assert.Equal("milvus", ((VectorStoreMetadata)store.GetService(typeof(VectorStoreMetadata))!).VectorStoreSystemName);
        Assert.Same(store, store.GetService(typeof(VectorStore)));
        await store.EnsureCollectionDeletedAsync("a");
        Assert.False(await store.CollectionExistsAsync("a"));

        store.Dispose();
        Assert.True(gateway.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.CollectionExistsAsync("a"));
    }
}
