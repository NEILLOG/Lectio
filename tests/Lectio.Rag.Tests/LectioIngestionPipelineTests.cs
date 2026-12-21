using System.Security.Cryptography;
using System.Text;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class LectioIngestionPipelineTests
{
    [Fact]
    public async Task IngestAsync_PersistsSectionsVectorsAndMetadata_WithDynamicDimensions()
    {
        byte[] rawBytes = Encoding.UTF8.GetBytes("sample document content");
        string expectedHash = Convert.ToHexStringLower(SHA256.HashData(rawBytes));

        FakeLectioPipeline lectioPipeline = new((_, req, _) => new PipelineResult
        {
            Document = new ParsedDocument
            {
                FileName = req.FileName,
                FileExtension = ".xlsx",
                DocumentKind = DocumentKind.Excel,
                Warnings = ["minor formatting warning"],
                Sections =
                [
                    new DocumentSection
                    {
                        Title = "Revenue Sheet",
                        SheetName = "Revenue",
                        PageNumber = 1,
                        Blocks =
                        [
                            new ParagraphBlock { Text = "Q1 revenue was $10M." },
                            new TableBlock
                            {
                                Headers = ["Quarter", "Amount"],
                                Rows = [["Q1", "10M"]],
                            },
                        ],
                        VisionDescription = "Bar chart showing upward trend.",
                    },
                    new DocumentSection
                    {
                        SlideNumber = 2,
                        SpeakerNotes = "Emphasize margin growth.",
                        Blocks = [new ParagraphBlock { Text = "Margin slide" }],
                    },
                    new DocumentSection
                    {
                        PageNumber = 3,
                        Blocks = [new ParagraphBlock { Text = "Appendix page" }],
                    },
                    new DocumentSection
                    {
                        Blocks = [new ParagraphBlock { Text = "Fallback section" }],
                    },
                ],
            },
            Chunks =
            [
                new DocumentChunk
                {
                    Index = 0,
                    Content = "Q1 revenue was $10M.",
                    EstimatedTokens = 6,
                    Source = new ChunkSourceMetadata
                    {
                        FileName = req.FileName,
                        DocumentKind = DocumentKind.Excel,
                        SheetName = "Revenue",
                    },
                },
                new DocumentChunk
                {
                    Index = 1,
                    Content = "Margin slide",
                    EstimatedTokens = 3,
                    Source = new ChunkSourceMetadata
                    {
                        FileName = req.FileName,
                        DocumentKind = DocumentKind.Excel,
                        SlideNumber = 2,
                    },
                },
            ],
        });

        FakeEmbeddingGenerator embeddingGenerator = new(
            inputs => inputs.Select((_, i) => new[] { i + 1f, 0f, 0f }).ToArray(),
            metadataDimensions: null,
            tokensPerItem: 15);

        using InMemoryLectioVectorStore vectorStore = new();
        InMemoryDocumentStore documentStore = new();

        LectioIngestionPipeline pipeline = new(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            new LectioVectorStoreOptions { CollectionName = "test_chunks" });

        // Also test non-seekable stream handling
        await using NonSeekableStream stream = new(rawBytes);

        IngestionResult result = await pipeline.IngestAsync(
            stream,
            new IngestionRequest
            {
                DocumentId = "doc-100",
                KnowledgeBaseId = "kb-finance",
                FileName = "financials.xlsx",
                Metadata = new Dictionary<string, string> { ["department"] = "finance" },
            });

        Assert.Equal("doc-100", result.DocumentId);
        Assert.Equal("kb-finance", result.KnowledgeBaseId);
        Assert.Equal(2, result.ChunkCount);
        Assert.Equal(4, result.SectionCount);
        Assert.Equal(30, result.EmbeddingTokensUsed);
        Assert.Single(result.Warnings);

        StoredDocumentRecord? storedDoc = await documentStore.GetDocumentAsync("doc-100");
        Assert.NotNull(storedDoc);
        Assert.Equal(expectedHash, storedDoc!.ContentHash);
        Assert.Equal("finance", storedDoc.Metadata["department"]);

        // Verify PageOrSheetKey priority: SheetName > SlideNumber > PageNumber > (SectionIndex + 1)
        StoredSectionRecord? sheetSection = await documentStore.GetSectionAsync("doc-100", "Revenue");
        Assert.NotNull(sheetSection);
        Assert.Contains("Q1 revenue was $10M.", sheetSection!.Content);
        Assert.Contains("| Quarter | Amount |", sheetSection.Content);
        Assert.Contains("### Vision Description", sheetSection.Content);

        StoredSectionRecord? slideSection = await documentStore.GetSectionAsync("doc-100", "2");
        Assert.NotNull(slideSection);
        Assert.Contains("### Speaker Notes", slideSection!.Content);

        Assert.NotNull(await documentStore.GetSectionAsync("doc-100", "3"));
        Assert.NotNull(await documentStore.GetSectionAsync("doc-100", "4"));

        // Verify vectors were indexed with dynamic 3-dim definition
        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "test_chunks",
            LectioVectorRecord.CreateCollectionDefinition(3));

        LectioVectorRecord? v0 = await collection.GetAsync("doc-100:0", new RecordRetrievalOptions { IncludeVectors = true });
        Assert.NotNull(v0);
        Assert.Equal([1f, 0f, 0f], v0!.Vector.ToArray());
        Assert.Equal("finance", v0.GetMetadata()["department"]);
    }

    [Fact]
    public async Task IngestAsync_OverwriteExisting_DeletesOldVectorsBeforeUpsertingNewOnes()
    {
        int runCount = 0;
        FakeLectioPipeline lectioPipeline = new((_, req, _) =>
        {
            int run = Interlocked.Increment(ref runCount);
            DocumentChunk[] chunks = run == 1
                ?
                [
                    CreateChunk(req.FileName, 0, "old-0"),
                    CreateChunk(req.FileName, 1, "old-1"),
                    CreateChunk(req.FileName, 2, "old-2"),
                ]
                :
                [
                    CreateChunk(req.FileName, 0, "new-0"),
                ];

            return new PipelineResult
            {
                Document = new ParsedDocument
                {
                    FileName = req.FileName,
                    FileExtension = ".txt",
                    DocumentKind = DocumentKind.Text,
                    Sections = [],
                },
                Chunks = chunks,
            };
        });

        FakeEmbeddingGenerator embeddingGenerator = new(
            inputs => inputs.Select(_ => new[] { 1f, 0f }).ToArray());
        using InMemoryLectioVectorStore vectorStore = new();
        InMemoryDocumentStore documentStore = new();

        LectioIngestionPipeline pipeline = new(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 2 });

        await using MemoryStream ms1 = new(Encoding.UTF8.GetBytes("v1"));
        await pipeline.IngestAsync(ms1, new IngestionRequest { DocumentId = "doc-1", FileName = "a.txt" });

        await using MemoryStream ms2 = new(Encoding.UTF8.GetBytes("v2"));
        await pipeline.IngestAsync(ms2, new IngestionRequest { DocumentId = "doc-1", FileName = "a.txt", OverwriteExisting = true });

        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(2));

        Assert.NotNull(await collection.GetAsync("doc-1:0"));
        Assert.Equal("new-0", (await collection.GetAsync("doc-1:0"))!.Content);
        Assert.Null(await collection.GetAsync("doc-1:1"));
        Assert.Null(await collection.GetAsync("doc-1:2"));
        Assert.Equal(["doc-1:0"], await documentStore.GetChunkIdsByDocumentAsync("doc-1"));
    }

    [Fact]
    public async Task DeleteDocumentAsync_RemovesBothVectorsAndDocumentStoreRecords()
    {
        FakeLectioPipeline lectioPipeline = new((_, req, _) => new PipelineResult
        {
            Document = new ParsedDocument
            {
                FileName = req.FileName,
                FileExtension = ".txt",
                DocumentKind = DocumentKind.Text,
                Sections = [new DocumentSection { PageNumber = 1, Blocks = [new ParagraphBlock { Text = "hello" }] }],
            },
            Chunks = [CreateChunk(req.FileName, 0, "hello"), CreateChunk(req.FileName, 1, "world")],
        });

        FakeEmbeddingGenerator embeddingGenerator = new(inputs => inputs.Select(_ => new[] { 1f, 0f }).ToArray());
        using InMemoryLectioVectorStore vectorStore = new();
        InMemoryDocumentStore documentStore = new();

        LectioIngestionPipeline pipeline = new(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 2 });

        await using MemoryStream ms = new(Encoding.UTF8.GetBytes("hello world"));
        await pipeline.IngestAsync(ms, new IngestionRequest { DocumentId = "doc-del", FileName = "del.txt" });

        await pipeline.DeleteDocumentAsync("doc-del");

        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(2));

        Assert.Null(await collection.GetAsync("doc-del:0"));
        Assert.Null(await collection.GetAsync("doc-del:1"));
        Assert.Null(await documentStore.GetDocumentAsync("doc-del"));
        Assert.Empty(await documentStore.GetChunkIdsByDocumentAsync("doc-del"));
    }

    [Fact]
    public async Task IngestAsync_WhenDocumentStoreFails_CompensatesByDeletingInsertedVectors()
    {
        FakeLectioPipeline lectioPipeline = new((_, req, _) => new PipelineResult
        {
            Document = new ParsedDocument
            {
                FileName = req.FileName,
                FileExtension = ".txt",
                DocumentKind = DocumentKind.Text,
                Sections = [],
            },
            Chunks = [CreateChunk(req.FileName, 0, "c0"), CreateChunk(req.FileName, 1, "c1")],
        });

        FakeEmbeddingGenerator embeddingGenerator = new(inputs => inputs.Select(_ => new[] { 1f, 0f }).ToArray());
        using InMemoryLectioVectorStore vectorStore = new();
        FailingDocumentStore failingStore = new();

        LectioIngestionPipeline pipeline = new(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            failingStore,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 2 });

        await using MemoryStream ms = new(Encoding.UTF8.GetBytes("data"));
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.IngestAsync(ms, new IngestionRequest { DocumentId = "doc-fail", FileName = "fail.txt" }));
        Assert.Equal(LectioErrorCodes.DocumentStoreFailed, ex.Code);
        Assert.IsType<InvalidOperationException>(ex.InnerException);

        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(2));

        Assert.Null(await collection.GetAsync("doc-fail:0"));
        Assert.Null(await collection.GetAsync("doc-fail:1"));
    }

    private static DocumentChunk CreateChunk(string fileName, int index, string text) => new()
    {
        Index = index,
        Content = text,
        EstimatedTokens = 2,
        Source = new ChunkSourceMetadata
        {
            FileName = fileName,
            DocumentKind = DocumentKind.Text,
        },
    };

    private sealed class NonSeekableStream : MemoryStream
    {
        public NonSeekableStream(byte[] buffer)
            : base(buffer)
        {
        }

        public override bool CanSeek => false;
    }

    private sealed class FailingDocumentStore : IDocumentStore
    {
        public Task UpsertDocumentAsync(
            StoredDocumentRecord document,
            IReadOnlyList<StoredSectionRecord> sections,
            IReadOnlyList<string> chunkIds,
            CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Simulated database write failure.");
        }

        public Task<StoredDocumentRecord?> GetDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredDocumentRecord?>(null);

        public Task<StoredSectionRecord?> GetSectionAsync(string documentId, string pageOrSheetKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredSectionRecord?>(null);

        public Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredKnowledgeBaseSummary>>([]);

        public Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
