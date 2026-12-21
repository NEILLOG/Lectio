using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class DeleteKnowledgeBaseTests
{
    private readonly HookedVectorStore _vectors = new();
    private readonly HookedDocumentStore _documents = new();

    [Fact]
    public async Task RemovesDocumentsVectorsAndOrphans_AcrossPages_WithoutTouchingOtherKnowledgeBases()
    {
        for (int i = 0; i < 120; i++)
        {
            await SeedAsync($"doc-{i}", "kb-1", 1);
        }

        await SeedAsync("other", "kb-2", 2);
        await SeedVectorsAsync("crashed", "kb-1", 1200);

        await CreatePipeline().DeleteKnowledgeBaseAsync("kb-1");

        Assert.Equal(["other:0", "other:1"], await _vectors.ReadIdsAsync());
        Assert.Equal(["other"], _documents.Documents.Keys);

        LectioRetrievalPipeline retrieval = new(
            new FakeEmbeddingGenerator(static i => [.. i.Select(static _ => new[] { 1f, 0f })]),
            _vectors,
            reranker: null,
            new LectioVectorStoreOptions { CollectionName = "chunks" });
        Assert.Empty((await retrieval.RetrieveAsync(new RetrievalRequest { Query = "q", KnowledgeBaseId = "kb-1" })).Hits);
        Assert.Equal(2, (await retrieval.RetrieveAsync(new RetrievalRequest { Query = "q", KnowledgeBaseId = "kb-2" })).Hits.Count);
    }

    [Theory]
    [InlineData("vector-delete", LectioErrorCodes.VectorStoreUnavailable)]
    [InlineData("vector-sweep", LectioErrorCodes.VectorStoreUnavailable)]
    [InlineData("document-delete", LectioErrorCodes.DocumentStoreFailed)]
    [InlineData("document-delete-kb", LectioErrorCodes.DocumentStoreFailed)]
    public async Task FailsPartWay_ThenCompletesWhenRepeated(string failingStep, string expectedCode)
    {
        await SeedAsync("doc-1", "kb-1", 2);
        await SeedAsync("doc-2", "kb-1", 2);
        await SeedAsync("other", "kb-2", 1);
        await SeedVectorsAsync("crashed", "kb-1", 3);

        int vectorDeletes = 0;
        _vectors.OnCall = op =>
        {
            if ((failingStep == "vector-delete" && op == "delete" && ++vectorDeletes == 2) ||
                (failingStep == "vector-sweep" && op == "get-filter"))
            {
                throw new VectorStoreException("down", new TimeoutException());
            }
        };
        _documents.OnCall = (op, id) =>
        {
            if ((failingStep == "document-delete" && op == "delete" && id == "doc-2") ||
                (failingStep == "document-delete-kb" && op == "delete-kb"))
            {
                throw new TimeoutException();
            }
        };

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => CreatePipeline().DeleteKnowledgeBaseAsync("kb-1"));
        Assert.Equal((expectedCode, true, LectioStage.Deleting), (ex.Code, ex.IsTransient, ex.Stage!.Value));
        if (failingStep == "vector-delete")
        {
            Assert.Equal(["doc-2", "other"], _documents.Documents.Keys);
        }

        _vectors.OnCall = null;
        _documents.OnCall = null;
        await CreatePipeline().DeleteKnowledgeBaseAsync("kb-1");

        Assert.Equal(["other:0"], await _vectors.ReadIdsAsync());
        Assert.Equal(["other"], _documents.Documents.Keys);
    }

    [Fact]
    public async Task VectorStoreWithoutFilteredReads_SkipsSweepAndSucceeds()
    {
        await SeedAsync("doc-1", "kb-1", 2);
        _vectors.OnCall = static op =>
        {
            if (op == "get-filter")
            {
                throw new NotSupportedException();
            }
        };

        await CreatePipeline().DeleteKnowledgeBaseAsync("kb-1");

        Assert.Empty(await _vectors.ReadIdsAsync());
        Assert.Empty(_documents.Documents);
    }

    [Fact]
    public async Task StoresThatNeverForget_FailInsteadOfLoopingForever()
    {
        await SeedVectorsAsync("crashed", "kb-1", 3);
        _vectors.IgnoreDeletes = true;
        LectioException vectorFailure = await Assert.ThrowsAsync<LectioException>(() => CreatePipeline().DeleteKnowledgeBaseAsync("kb-1"));
        Assert.Equal(LectioErrorCodes.VectorStoreFailed, vectorFailure.Code);

        await SeedAsync("doc-1", "kb-1", 1);
        _documents.IgnoreDeletes = true;
        LectioException documentFailure = await Assert.ThrowsAsync<LectioException>(() => CreatePipeline().DeleteKnowledgeBaseAsync("kb-1"));
        Assert.Equal(LectioErrorCodes.DocumentStoreFailed, documentFailure.Code);
    }

    [Fact]
    public async Task UnknownKnowledgeBaseOrCollection_IsNoOp_AndCancellationIsNotWrapped()
    {
        await CreatePipeline().DeleteKnowledgeBaseAsync("missing");

        await SeedAsync("doc-1", "kb-1", 1);
        await CreatePipeline().DeleteKnowledgeBaseAsync("missing");
        Assert.Single(_documents.Documents);

        using CancellationTokenSource cts = new();
        _documents.OnCall = (op, _) => cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreatePipeline().DeleteKnowledgeBaseAsync("kb-1", cancellationToken: cts.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => CreatePipeline().DeleteKnowledgeBaseAsync(" "));
    }

    private LectioIngestionPipeline CreatePipeline() => new(
        new FakeLectioPipeline(static (_, _, _) => throw new NotSupportedException()),
        new FakeEmbeddingGenerator(static _ => []),
        _vectors,
        _documents,
        new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 2 });

    private async Task SeedAsync(string documentId, string knowledgeBaseId, int chunkCount)
    {
        await SeedVectorsAsync(documentId, knowledgeBaseId, chunkCount);
        _documents.Add(documentId, knowledgeBaseId, [.. Enumerable.Range(0, chunkCount).Select(i => $"{documentId}:{i}")]);
    }

    private Task SeedVectorsAsync(string documentId, string knowledgeBaseId, int chunkCount) => _vectors
        .GetCollection<string, LectioVectorRecord>("chunks", LectioVectorRecord.CreateCollectionDefinition(2))
        .UpsertAsync(Enumerable.Range(0, chunkCount).Select(i => new LectioVectorRecord
        {
            Id = $"{documentId}:{i}",
            DocumentId = documentId,
            KnowledgeBaseId = knowledgeBaseId,
            ChunkIndex = i,
            Vector = new[] { 1f, 0f },
        }));
}
