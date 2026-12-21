using Lectio.Abstractions;
using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag.Milvus.Tests;

/// <summary>Runs the real ingestion and retrieval pipelines on a Milvus store; shared by the unit and live tests.</summary>
internal sealed class KnowledgeBaseScenario
{
    public const string Deleted = "kb-deleted";
    public const string Kept = "kb \"kept\" 中文";

    private const int Dimensions = 4;
    private const int PagesPerDocument = 3;

    private readonly VectorStore _store;
    private readonly string _collection;
    private readonly LectioRetrievalPipeline _retrieval;

    public KnowledgeBaseScenario(VectorStore store, string collection)
    {
        _store = store;
        _collection = collection;
        LectioVectorStoreOptions options = new() { CollectionName = collection, VectorDimensions = Dimensions };
        PageEmbeddingGenerator embeddings = new();
        Ingestion = new LectioIngestionPipeline(new PagePipeline(), embeddings, store, Documents, options);
        _retrieval = new LectioRetrievalPipeline(embeddings, store, reranker: null, options);
    }

    public InMemoryDocumentStore Documents { get; } = new();

    public LectioIngestionPipeline Ingestion { get; }

    public async Task RunAsync()
    {
        await SeedAsync();

        Assert.Equal(["a1:0", "a1:1", "a1:2", "a2:0", "a2:1", "a2:2", "orphan:0"], await RetrieveAsync(Deleted));
        Assert.Equal(["b1:0", "b1:1", "b1:2"], await RetrieveAsync(Kept));

        Assert.Equal(["a1:0", "a1:1", "a1:2"], await RetrieveAsync(Deleted, ("FileName", ["a1.pdf", "b1.pdf"])));
        Assert.Equal(["a1:0", "a1:2", "a2:0", "a2:2"], await RetrieveAsync(Deleted, ("PageNumber", ["1", "3"])));
        Assert.Equal(["a1:1", "a2:1"], await RetrieveAsync(Deleted, ("PageNumber", ["2"])));
        Assert.Equal(["a2:0", "a2:1"], await RetrieveAsync(Deleted, ("FileName", ["a2.pdf", "b1.pdf"]), ("PageNumber", ["1", "2"])));

        await Ingestion.DeleteKnowledgeBaseAsync(Deleted);
        await AssertOnlyKeptRemainsAsync();

        await Ingestion.DeleteKnowledgeBaseAsync(Deleted);
        await AssertOnlyKeptRemainsAsync();
    }

    /// <summary>Ingests two documents and one untracked vector to delete, and one document to keep.</summary>
    public async Task SeedAsync()
    {
        await IngestAsync("a1", Deleted);
        await IngestAsync("a2", Deleted);
        await IngestAsync("b1", Kept);
        await UpsertOrphansAsync(1);
    }

    /// <summary>Writes vectors the document store knows nothing about.</summary>
    public Task UpsertOrphansAsync(int count) => Collection().UpsertAsync(Enumerable.Range(0, count).Select(i => new LectioVectorRecord
    {
        Id = LectioVectorRecord.FormatRecordId("orphan", i),
        DocumentId = "orphan",
        KnowledgeBaseId = Deleted,
        FileName = "orphan.pdf",
        DocumentKind = "Pdf",
        ChunkIndex = i,
        Content = "orphan",
        Vector = new float[] { 1, 0, 0, 0 },
    }));

    public async Task AssertOnlyKeptRemainsAsync()
    {
        Assert.Empty(await RetrieveAsync(Deleted));
        Assert.Empty(await Collection().GetAsync(r => r.KnowledgeBaseId == Deleted, 10).ToListAsync());
        Assert.Empty(await Documents.ListDocumentsAsync(Deleted));

        Assert.Equal(["b1:0", "b1:1", "b1:2"], await RetrieveAsync(Kept));
        Assert.Equal("b1", Assert.Single(await Documents.ListDocumentsAsync(Kept)).DocumentId);
    }

    private VectorStoreCollection<string, LectioVectorRecord> Collection() =>
        _store.GetCollection<string, LectioVectorRecord>(_collection, LectioVectorRecord.CreateCollectionDefinition(Dimensions));

    private Task IngestAsync(string documentId, string knowledgeBaseId) => Ingestion.IngestAsync(
        new MemoryStream([1]),
        new IngestionRequest { DocumentId = documentId, KnowledgeBaseId = knowledgeBaseId, FileName = $"{documentId}.pdf" });

    private async Task<IEnumerable<string>> RetrieveAsync(string knowledgeBaseId, params (string Field, string[] Values)[] anyOf)
    {
        RetrievalResult result = await _retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "page 1",
            KnowledgeBaseId = knowledgeBaseId,
            TopK = 20,
            AnyOfFilters = anyOf.ToDictionary(static f => f.Field, static f => (IReadOnlyList<string>)f.Values),
        });
        return result.Hits.Select(static h => h.ChunkId).Order(StringComparer.Ordinal);
    }

    /// <summary>Produces one chunk per page.</summary>
    private sealed class PagePipeline : ILectioPipeline
    {
        public async Task<PipelineResult> ProcessAsync(
            Stream content, ParseRequest request, PipelineOptions? options = null, CancellationToken cancellationToken = default) => new()
            {
                Document = await ParseOnlyAsync(content, request, cancellationToken),
                Chunks =
                [
                    .. Enumerable.Range(1, PagesPerDocument).Select(page => new DocumentChunk
                    {
                        Index = page - 1,
                        Content = $"page {page}",
                        EstimatedTokens = 2,
                        Source = new ChunkSourceMetadata { FileName = request.FileName, DocumentKind = DocumentKind.Pdf, PageNumber = page },
                    }),
                ],
            };

        public Task<ParsedDocument> ParseOnlyAsync(
            Stream content, ParseRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new ParsedDocument
            {
                FileName = request.FileName,
                FileExtension = ".pdf",
                DocumentKind = DocumentKind.Pdf,
                Sections = [],
            });
    }

    /// <summary>Embeds "page N" as a vector that differs per page.</summary>
    private sealed class PageEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(
                values.Select(static v => new Embedding<float>(new float[] { 1, v[^1] - '0', 0, 0 }))));

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
