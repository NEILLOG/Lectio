using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class LectioRagServiceCollectionExtensionsTests
{
    [Fact]
    public void AddLectioRag_WithFluentBuilder_ResolvesFullGraph()
    {
        ServiceCollection services = new();
        services.AddSingleton<ILectioPipeline>(CreateStubLectioPipeline());

        ILectioRagBuilder builder = services
            .AddLectioRag(o => o.CollectionName = "initial_chunks")
            .ConfigureVectorStore(o =>
            {
                o.CollectionName = "di_chunks";
                o.VectorDimensions = 384;
            })
            .UseInMemoryStores()
            .UseOpenAiCompatibleEmbedding(o =>
            {
                o.Endpoint = "http://localhost:8000/v1";
                o.Model = "bge-m3";
            })
            .UseHttpReranker(o =>
            {
                o.Endpoint = "http://localhost:8001/v1";
                o.Model = "bge-reranker";
            });

        Assert.Same(services, builder.Services);

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        Assert.IsType<InMemoryDocumentStore>(provider.GetRequiredService<IDocumentStore>());
        Assert.IsType<InMemoryLectioVectorStore>(provider.GetRequiredService<VectorStore>());
        Assert.IsType<OpenAiCompatibleEmbeddingGenerator>(provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>());
        Assert.IsType<HttpReranker>(provider.GetRequiredService<IReranker>());
        Assert.IsType<LectioIngestionPipeline>(provider.GetRequiredService<IIngestionPipeline>());
        Assert.IsType<LectioRetrievalPipeline>(provider.GetRequiredService<IRetrievalPipeline>());

        LectioVectorStoreOptions vectorOptions = provider.GetRequiredService<IOptions<LectioVectorStoreOptions>>().Value;
        Assert.Equal("di_chunks", vectorOptions.CollectionName);
        Assert.Equal(384, vectorOptions.VectorDimensions);
    }

    [Fact]
    public async Task ConfigureIngestion_ReachesResolvedPipeline()
    {
        ServiceCollection services = new();
        services.AddSingleton<ILectioPipeline>(CreateStubLectioPipeline());
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
            new FakeEmbeddingGenerator(static inputs => inputs.Select(static _ => new[] { 1f, 0f }).ToArray()));
        services.AddLectioRag().UseInMemoryStores().ConfigureIngestion(static o => o.ProgressBatchSize = 0);

        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Throws<ArgumentOutOfRangeException>(() => provider.GetRequiredService<IIngestionPipeline>());
    }

    [Fact]
    public void AddLectioRag_RespectsExternallyPreRegisteredServices_AndScopedDocumentStore()
    {
        ServiceCollection services = new();
        services.AddSingleton<ILectioPipeline>(CreateStubLectioPipeline());

        var externalEmbedding = new FakeEmbeddingGenerator(static inputs => inputs.Select(static _ => new[] { 1f, 0f }).ToArray());
        var externalVectorStore = new CustomVectorStore();

        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(externalEmbedding);
        services.AddSingleton<VectorStore>(externalVectorStore);
        services.AddScoped<IDocumentStore, CustomScopedDocumentStore>();
        services.AddSingleton<IReranker, CustomReranker>();

        services.AddLectioRag(o => o.CollectionName = "external_chunks");

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        using IServiceScope scope1 = provider.CreateScope();
        using IServiceScope scope2 = provider.CreateScope();

        Assert.Same(externalEmbedding, scope1.ServiceProvider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>());
        Assert.Same(externalVectorStore, scope1.ServiceProvider.GetRequiredService<VectorStore>());
        Assert.IsType<CustomReranker>(scope1.ServiceProvider.GetRequiredService<IReranker>());

        IDocumentStore store1a = scope1.ServiceProvider.GetRequiredService<IDocumentStore>();
        IDocumentStore store1b = scope1.ServiceProvider.GetRequiredService<IDocumentStore>();
        IDocumentStore store2 = scope2.ServiceProvider.GetRequiredService<IDocumentStore>();

        Assert.IsType<CustomScopedDocumentStore>(store1a);
        Assert.Same(store1a, store1b);
        Assert.NotSame(store1a, store2);

        Assert.IsType<LectioIngestionPipeline>(scope1.ServiceProvider.GetRequiredService<IIngestionPipeline>());
        Assert.IsType<LectioRetrievalPipeline>(scope1.ServiceProvider.GetRequiredService<IRetrievalPipeline>());
    }

    [Fact]
    public void FluentBuilderOverrides_ReplaceInMemoryAndDefaultImplementations()
    {
        ServiceCollection services = new();
        services.AddSingleton<ILectioPipeline>(CreateStubLectioPipeline());
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
            new FakeEmbeddingGenerator(static inputs => inputs.Select(static _ => new[] { 1f, 0f }).ToArray()));

        services
            .AddLectioRag()
            .UseInMemoryStores()
            .UseHttpReranker(o =>
            {
                o.Endpoint = "http://localhost:8001/v1";
                o.Model = "bge-reranker";
            })
            .UseDocumentStore<CustomScopedDocumentStore>()
            .UseVectorStore<CustomVectorStore>()
            .UseReranker<CustomReranker>();

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        using IServiceScope scope1 = provider.CreateScope();
        using IServiceScope scope2 = provider.CreateScope();

        Assert.IsType<CustomScopedDocumentStore>(scope1.ServiceProvider.GetRequiredService<IDocumentStore>());
        Assert.NotSame(
            scope1.ServiceProvider.GetRequiredService<IDocumentStore>(),
            scope2.ServiceProvider.GetRequiredService<IDocumentStore>());

        Assert.IsType<CustomVectorStore>(scope1.ServiceProvider.GetRequiredService<VectorStore>());
        Assert.Same(
            scope1.ServiceProvider.GetRequiredService<VectorStore>(),
            scope2.ServiceProvider.GetRequiredService<VectorStore>());

        Assert.IsType<CustomReranker>(scope1.ServiceProvider.GetRequiredService<IReranker>());
        Assert.IsType<LectioIngestionPipeline>(scope1.ServiceProvider.GetRequiredService<IIngestionPipeline>());
        Assert.IsType<LectioRetrievalPipeline>(scope1.ServiceProvider.GetRequiredService<IRetrievalPipeline>());
    }

    [Fact]
    public void AddLectioRag_WithoutReranker_ResolvesRetrievalPipelineCleanly()
    {
        ServiceCollection services = new();
        services.AddSingleton<ILectioPipeline>(CreateStubLectioPipeline());
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
            new FakeEmbeddingGenerator(static inputs => inputs.Select(static _ => new[] { 1f, 0f }).ToArray()));

        services
            .AddLectioRag()
            .UseInMemoryStores();

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        Assert.Null(provider.GetService<IReranker>());
        Assert.IsType<LectioRetrievalPipeline>(provider.GetRequiredService<IRetrievalPipeline>());
    }

    private static FakeLectioPipeline CreateStubLectioPipeline() =>
        new((_, req, _) => new PipelineResult
        {
            Document = new ParsedDocument
            {
                FileName = req.FileName,
                FileExtension = ".txt",
                DocumentKind = DocumentKind.Text,
            },
        });

    private sealed class CustomScopedDocumentStore : IDocumentStore
    {
        public Task UpsertDocumentAsync(
            StoredDocumentRecord document,
            IReadOnlyList<StoredSectionRecord> sections,
            IReadOnlyList<string> chunkIds,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<StoredDocumentRecord?> GetDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredDocumentRecord?>(null);

        public Task<StoredSectionRecord?> GetSectionAsync(string documentId, string pageOrSheetKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredSectionRecord?>(null);

        public Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredKnowledgeBaseSummary>>([]);

        public Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class CustomVectorStore : VectorStore
    {
        private readonly InMemoryLectioVectorStore _inner = new();

        public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
            string name,
            VectorStoreCollectionDefinition? definition = null) =>
            _inner.GetCollection<TKey, TRecord>(name, definition);

        public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
            string name,
            VectorStoreCollectionDefinition definition) =>
            _inner.GetDynamicCollection(name, definition);

        public override IAsyncEnumerable<string> ListCollectionNamesAsync(CancellationToken cancellationToken = default) =>
            _inner.ListCollectionNamesAsync(cancellationToken);

        public override Task<bool> CollectionExistsAsync(string name, CancellationToken cancellationToken = default) =>
            _inner.CollectionExistsAsync(name, cancellationToken);

        public override Task EnsureCollectionDeletedAsync(string name, CancellationToken cancellationToken = default) =>
            _inner.EnsureCollectionDeletedAsync(name, cancellationToken);

        public override object? GetService(Type serviceType, object? serviceKey = null) =>
            _inner.GetService(serviceType, serviceKey);
    }

    private sealed class CustomReranker : IReranker
    {
        public Task<IReadOnlyList<RerankResult>> RerankAsync(
            string query,
            IReadOnlyList<RerankCandidate> candidates,
            RerankOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RerankResult>>([]);
    }
}
