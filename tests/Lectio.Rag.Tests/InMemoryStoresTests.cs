using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class InMemoryStoresTests
{
    [Fact]
    public async Task SectionIndex_RoundTripsThroughVectorRecordAndInMemoryCollection()
    {
        DocumentChunk chunk = new()
        {
            Index = 3,
            Content = "body",
            EstimatedTokens = 1,
            Source = new ChunkSourceMetadata { FileName = "a.md", DocumentKind = DocumentKind.Text, SectionIndex = 5 },
        };
        LectioVectorRecord record = LectioVectorRecord.FromChunk(chunk, "doc", "kb", new float[] { 1f, 0f });
        Assert.Equal(5, record.SectionIndex);
        Assert.Equal(5, record.ToChunkSourceMetadata().SectionIndex);
        Assert.Contains(
            LectioVectorRecord.CreateCollectionDefinition(2).Properties,
            static p => p.Name == nameof(LectioVectorRecord.SectionIndex) && p.Type == typeof(int?));

        using InMemoryLectioVectorStore store = new();
        VectorStoreCollection<string, LectioVectorRecord> collection =
            store.GetCollection<string, LectioVectorRecord>("c", LectioVectorRecord.CreateCollectionDefinition(2));
        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(record);

        Assert.Equal(5, (await collection.GetAsync(record.Id))!.SectionIndex);
        Assert.Equal(5, (await collection.SearchAsync(new float[] { 1f, 0f }, 1).SingleAsync()).Record.SectionIndex);

        LectioVectorRecord legacy = LectioVectorRecord.FromChunk(chunk with { Source = chunk.Source with { SectionIndex = null } }, "doc", "kb", new float[] { 1f, 0f });
        Assert.Null(legacy.ToChunkSourceMetadata().SectionIndex);
    }

    [Fact]
    public async Task InMemoryDocumentStore_SupportsCrudNormalizationAndKnowledgeBaseSummaries()
    {
        InMemoryDocumentStore store = new();
        DateTimeOffset t1 = new(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = new(2026, 1, 12, 9, 30, 0, TimeSpan.Zero);

        await store.UpsertDocumentAsync(
            new StoredDocumentRecord
            {
                DocumentId = "doc-1",
                KnowledgeBaseId = "finance",
                FileName = "report.xlsx",
                FileExtension = ".xlsx",
                DocumentKind = DocumentKind.Excel,
                ChunkCount = 2,
                CreatedAt = t1,
                UpdatedAt = t1,
            },
            [
                new StoredSectionRecord
                {
                    DocumentId = "doc-1",
                    SectionIndex = 0,
                    PageOrSheetKey = "Revenue",
                    SheetName = "Revenue",
                    Content = "## Sheet: Revenue\n\n100M",
                },
                new StoredSectionRecord
                {
                    DocumentId = "doc-1",
                    SectionIndex = 1,
                    PageOrSheetKey = "2",
                    PageNumber = 2,
                    Content = "## Page 2\n\nNotes",
                },
            ],
            ["doc-1:0", "doc-1:1"]);

        await store.UpsertDocumentAsync(
            new StoredDocumentRecord
            {
                DocumentId = "doc-2",
                KnowledgeBaseId = "finance",
                FileName = "budget.pdf",
                FileExtension = ".pdf",
                DocumentKind = DocumentKind.Pdf,
                ChunkCount = 1,
                CreatedAt = t2,
                UpdatedAt = t2,
            },
            [],
            ["doc-2:0"]);

        await store.UpsertDocumentAsync(
            new StoredDocumentRecord
            {
                DocumentId = "doc-3",
                KnowledgeBaseId = "hr",
                FileName = "handbook.docx",
                FileExtension = ".docx",
                DocumentKind = DocumentKind.Word,
                ChunkCount = 1,
                CreatedAt = t1,
                UpdatedAt = t1,
            },
            [],
            ["doc-3:0"]);

        Assert.NotNull(await store.GetDocumentAsync("doc-1"));
        Assert.Equal(["doc-1:0", "doc-1:1"], await store.GetChunkIdsByDocumentAsync("doc-1"));

        // Case-insensitive sheet lookup and trimmed/zero-padded page lookup
        StoredSectionRecord? sheetSection = await store.GetSectionAsync("doc-1", "  revenue ");
        Assert.NotNull(sheetSection);
        Assert.Equal("Revenue", sheetSection!.SheetName);

        StoredSectionRecord? pageSection = await store.GetSectionAsync("doc-1", " 02 ");
        Assert.NotNull(pageSection);
        Assert.Equal(2, pageSection!.PageNumber);

        IReadOnlyList<StoredKnowledgeBaseSummary> kbs = await store.ListKnowledgeBasesAsync();
        Assert.Equal(2, kbs.Count);
        Assert.Equal("finance", kbs[0].Id);
        Assert.Equal(2, kbs[0].DocumentCount);
        Assert.Equal(t2, kbs[0].UpdatedAt);
        Assert.Equal("hr", kbs[1].Id);
        Assert.Equal(1, kbs[1].DocumentCount);

        await store.DeleteDocumentAsync("doc-1");
        Assert.Null(await store.GetDocumentAsync("doc-1"));
        Assert.Null(await store.GetSectionAsync("doc-1", "Revenue"));
        Assert.Empty(await store.GetChunkIdsByDocumentAsync("doc-1"));
    }

    [Fact]
    public async Task InMemoryLectioVectorStore_SupportsLifecycleCrudSearchAndFiltering()
    {
        using InMemoryLectioVectorStore vectorStore = new();
        VectorStoreCollectionDefinition definition = LectioVectorRecord.CreateCollectionDefinition(
            dimensions: 3,
            distanceFunction: DistanceFunction.CosineSimilarity);

        VectorStoreCollection<string, LectioVectorRecord> collection =
            vectorStore.GetCollection<string, LectioVectorRecord>("chunks", definition);

        Assert.False(await collection.CollectionExistsAsync());
        await collection.EnsureCollectionExistsAsync();
        Assert.True(await collection.CollectionExistsAsync());

        LectioVectorRecord r1 = new()
        {
            Id = "doc-1:0",
            DocumentId = "doc-1",
            KnowledgeBaseId = "kb-a",
            FileName = "a.txt",
            DocumentKind = "Text",
            ChunkIndex = 0,
            Content = "alpha",
            Vector = new[] { 1f, 0f, 0f },
        };

        LectioVectorRecord r2 = new()
        {
            Id = "doc-1:1",
            DocumentId = "doc-1",
            KnowledgeBaseId = "kb-a",
            FileName = "a.txt",
            DocumentKind = "Text",
            ChunkIndex = 1,
            Content = "beta",
            Vector = new[] { 0.8f, 0.6f, 0f },
        };

        LectioVectorRecord r3 = new()
        {
            Id = "doc-2:0",
            DocumentId = "doc-2",
            KnowledgeBaseId = "kb-b",
            FileName = "b.txt",
            DocumentKind = "Text",
            ChunkIndex = 0,
            Content = "gamma",
            Vector = new[] { 0f, 1f, 0f },
        };

        await collection.UpsertAsync([r1, r2, r3]);

        LectioVectorRecord? fetchedWithoutVector = await collection.GetAsync("doc-1:0");
        Assert.NotNull(fetchedWithoutVector);
        Assert.True(fetchedWithoutVector!.Vector.IsEmpty);

        LectioVectorRecord? fetchedWithVector = await collection.GetAsync(
            "doc-1:0",
            new RecordRetrievalOptions { IncludeVectors = true });
        Assert.NotNull(fetchedWithVector);
        Assert.Equal([1f, 0f, 0f], fetchedWithVector!.Vector.ToArray());

        List<VectorSearchResult<LectioVectorRecord>> hits = [];
        await foreach (VectorSearchResult<LectioVectorRecord> hit in collection.SearchAsync(
                           new ReadOnlyMemory<float>([1f, 0f, 0f]),
                           top: 5,
                           new VectorSearchOptions<LectioVectorRecord>
                           {
                               Filter = r => r.KnowledgeBaseId == "kb-a",
                               ScoreThreshold = 0.75,
                           }))
        {
            hits.Add(hit);
        }

        Assert.Equal(2, hits.Count);
        Assert.Equal("doc-1:0", hits[0].Record.Id);
        Assert.Equal(1.0, hits[0].Score!.Value, precision: 5);
        Assert.Equal("doc-1:1", hits[1].Record.Id);
        Assert.Equal(0.8, hits[1].Score!.Value, precision: 5);

        await collection.DeleteAsync("doc-1:0");
        Assert.Null(await collection.GetAsync("doc-1:0"));

        List<string> collectionNames = [];
        await foreach (string name in vectorStore.ListCollectionNamesAsync())
        {
            collectionNames.Add(name);
        }

        Assert.Equal(["chunks"], collectionNames);

        await collection.EnsureCollectionDeletedAsync();
        Assert.False(await collection.CollectionExistsAsync());
    }
}
