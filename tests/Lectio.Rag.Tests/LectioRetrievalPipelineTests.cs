using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class LectioRetrievalPipelineTests
{
    [Fact]
    public async Task RetrieveAsync_WithoutReranker_FiltersByMinScoreAndTopK()
    {
        using InMemoryLectioVectorStore vectorStore = await SeedVectorStoreAsync();
        FakeEmbeddingGenerator embedder = new(inputs => inputs.Select(_ => new[] { 1f, 0f, 0f }).ToArray());

        LectioRetrievalPipeline pipeline = new(
            embedder,
            vectorStore,
            reranker: null,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 3 });

        RetrievalResult result = await pipeline.RetrieveAsync(new RetrievalRequest
        {
            Query = "alpha query",
            KnowledgeBaseId = "kb-1",
            TopK = 2,
            MinScore = 0.6,
        });

        Assert.False(result.Reranked);
        Assert.Equal(2, result.Hits.Count);
        Assert.All(result.Hits, h =>
        {
            Assert.Null(h.RerankScore);
            Assert.Equal(h.VectorScore, h.FinalScore);
            Assert.True(h.FinalScore >= 0.6);
            Assert.Equal("kb-1", h.KnowledgeBaseId);
        });
        Assert.Equal("doc-1:0", result.Hits[0].ChunkId);
    }

    [Fact]
    public async Task RetrieveAsync_WithReranker_ExpandsRecallTopK_AndPreservesVectorAndRerankScores()
    {
        using InMemoryLectioVectorStore vectorStore = await SeedLargeVectorStoreAsync(25);
        FakeEmbeddingGenerator embedder = new(inputs => inputs.Select(_ => new[] { 1f, 0f, 0f }).ToArray());

        FakeReranker reranker = new((_, candidates, options) =>
        {
            // Promote the 10th candidate ("doc-1:9") to top score 0.99
            return candidates
                .Select((c, i) => new RerankResult
                {
                    Id = c.Id,
                    OriginalIndex = i,
                    Score = c.Id == "doc-1:9" ? 0.99 : 0.1 + (0.01 * i),
                })
                .OrderByDescending(r => r.Score)
                .Take(options?.TopN ?? candidates.Count)
                .ToArray();
        });

        LectioRetrievalPipeline pipeline = new(
            embedder,
            vectorStore,
            reranker,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 3 });

        // TopK = 3, RecallTopK = null -> automatically expands to Max(3 * 3, 20) = 20
        RetrievalResult result = await pipeline.RetrieveAsync(new RetrievalRequest
        {
            Query = "find promoted chunk",
            KnowledgeBaseId = "kb-1",
            TopK = 3,
            EnableRerank = true,
        });

        Assert.True(result.Reranked);
        Assert.Equal(20, result.TotalCandidates);
        Assert.Equal(20, reranker.LastCandidateCount);
        Assert.Equal(3, result.Hits.Count);
        Assert.Equal("doc-1:9", result.Hits[0].ChunkId);
        Assert.Equal(0.99, result.Hits[0].RerankScore!.Value, precision: 5);
        Assert.Equal(0.99, result.Hits[0].FinalScore, precision: 5);
        Assert.True(result.Hits[0].VectorScore > 0);
    }

    [Fact]
    public async Task RetrieveAsync_WithExplicitRecallTopKAndDisabledRerank_HonorsSettings()
    {
        using InMemoryLectioVectorStore vectorStore = await SeedLargeVectorStoreAsync(10);
        FakeEmbeddingGenerator embedder = new(inputs => inputs.Select(_ => new[] { 1f, 0f, 0f }).ToArray());
        FakeReranker reranker = new((_, _, _) => throw new InvalidOperationException("Reranker must not be called when EnableRerank=false."));

        LectioRetrievalPipeline pipeline = new(
            embedder,
            vectorStore,
            reranker,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 3 });

        RetrievalResult result = await pipeline.RetrieveAsync(new RetrievalRequest
        {
            Query = "test",
            KnowledgeBaseId = "kb-1",
            TopK = 2,
            RecallTopK = 2,
            EnableRerank = false,
        });

        Assert.False(result.Reranked);
        Assert.Equal(2, result.Hits.Count);
    }

    [Fact]
    public async Task RetrieveAsync_FiltersByKnowledgeBaseStandardFieldsAndCustomMetadataJson()
    {
        using InMemoryLectioVectorStore vectorStore = await SeedVectorStoreAsync();
        FakeEmbeddingGenerator embedder = new(inputs => inputs.Select(_ => new[] { 1f, 0f, 0f }).ToArray());

        LectioRetrievalPipeline pipeline = new(
            embedder,
            vectorStore,
            reranker: null,
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 3 });

        // Filter by standard field PageNumber + custom MetadataJson key "department"
        RetrievalResult result = await pipeline.RetrieveAsync(new RetrievalRequest
        {
            Query = "anything",
            KnowledgeBaseId = "kb-1",
            TopK = 5,
            Filters = new Dictionary<string, string>
            {
                ["PageNumber"] = "2",
                ["department"] = "legal",
            },
        });

        Assert.Single(result.Hits);
        Assert.Equal("doc-2:0", result.Hits[0].ChunkId);
        Assert.Equal("legal", result.Hits[0].Metadata!["department"]);
        Assert.Equal(2, result.Hits[0].Source.PageNumber);
    }

    [Fact]
    public async Task RetrieveAsync_NonExistentCollection_ReturnsEmptyResult()
    {
        using InMemoryLectioVectorStore vectorStore = new();
        FakeEmbeddingGenerator embedder = new(inputs => inputs.Select(_ => new[] { 1f, 0f, 0f }).ToArray());

        LectioRetrievalPipeline pipeline = new(
            embedder,
            vectorStore,
            reranker: null,
            new LectioVectorStoreOptions { CollectionName = "missing", VectorDimensions = 3 });

        RetrievalResult result = await pipeline.RetrieveAsync(new RetrievalRequest { Query = "hello" });

        Assert.Empty(result.Hits);
        Assert.Equal(0, result.TotalCandidates);
        Assert.False(result.Reranked);
    }

    private static async Task<InMemoryLectioVectorStore> SeedVectorStoreAsync()
    {
        InMemoryLectioVectorStore vectorStore = new();
        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(3));

        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(
        [
            new LectioVectorRecord
            {
                Id = "doc-1:0",
                DocumentId = "doc-1",
                KnowledgeBaseId = "kb-1",
                FileName = "a.pdf",
                DocumentKind = nameof(DocumentKind.Pdf),
                ChunkIndex = 0,
                PageNumber = 1,
                Content = "Highest vector match",
                MetadataJson = """{"department":"finance"}""",
                Vector = new[] { 1f, 0f, 0f },
            },
            new LectioVectorRecord
            {
                Id = "doc-2:0",
                DocumentId = "doc-2",
                KnowledgeBaseId = "kb-1",
                FileName = "b.pdf",
                DocumentKind = nameof(DocumentKind.Pdf),
                ChunkIndex = 0,
                PageNumber = 2,
                Content = "Legal match on page 2",
                MetadataJson = """{"department":"legal"}""",
                Vector = new[] { 0.8f, 0.6f, 0f },
            },
            new LectioVectorRecord
            {
                Id = "doc-3:0",
                DocumentId = "doc-3",
                KnowledgeBaseId = "kb-1",
                FileName = "c.pdf",
                DocumentKind = nameof(DocumentKind.Pdf),
                ChunkIndex = 0,
                PageNumber = 1,
                Content = "Low similarity",
                MetadataJson = """{"department":"legal"}""",
                Vector = new[] { 0.2f, 0.98f, 0f },
            },
            new LectioVectorRecord
            {
                Id = "doc-other:0",
                DocumentId = "doc-other",
                KnowledgeBaseId = "kb-2",
                FileName = "other.pdf",
                DocumentKind = nameof(DocumentKind.Pdf),
                ChunkIndex = 0,
                PageNumber = 2,
                Content = "Other KB isolated",
                MetadataJson = """{"department":"legal"}""",
                Vector = new[] { 1f, 0f, 0f },
            },
        ]);

        return vectorStore;
    }

    private static async Task<InMemoryLectioVectorStore> SeedLargeVectorStoreAsync(int count)
    {
        InMemoryLectioVectorStore vectorStore = new();
        VectorStoreCollection<string, LectioVectorRecord> collection = vectorStore.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(3));

        await collection.EnsureCollectionExistsAsync();
        List<LectioVectorRecord> records = new(count);
        for (int i = 0; i < count; i++)
        {
            float angle = i * 0.05f;
            records.Add(new LectioVectorRecord
            {
                Id = $"doc-1:{i}",
                DocumentId = "doc-1",
                KnowledgeBaseId = "kb-1",
                FileName = "large.pdf",
                DocumentKind = nameof(DocumentKind.Pdf),
                ChunkIndex = i,
                Content = $"Chunk {i}",
                Vector = new[] { MathF.Cos(angle), MathF.Sin(angle), 0f },
            });
        }

        await collection.UpsertAsync(records);
        return vectorStore;
    }
}
