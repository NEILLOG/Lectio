using Grpc.Core;

using Lectio.Abstractions;
using Lectio.Rag;

namespace Lectio.Rag.Milvus.Tests;

public sealed class KnowledgeBaseDeletionTests
{
    [Fact]
    public async Task DeletesOneKnowledgeBaseIncludingOrphansAndIsRepeatable()
    {
        using FakeMilvusGateway gateway = RowStoringMilvusGateway.Create();
        using LectioMilvusVectorStore store = Store(gateway);

        await new KnowledgeBaseScenario(store, "chunks").RunAsync();

        string knowledgeBase = $"KnowledgeBaseId == \"{KnowledgeBaseScenario.Deleted}\"";
        Assert.Contains(gateway.Queries, q => q.Expression == knowledgeBase);
        Assert.Contains(gateway.Searches, s => s.Expression == $"{knowledgeBase} and FileName in [\"a1.pdf\", \"b1.pdf\"]");
        Assert.Contains(gateway.Searches, s => s.Expression == $"{knowledgeBase} and PageNumber in [1, 3]");
        Assert.Contains(gateway.Searches, s => s.Expression == $"{knowledgeBase} and PageNumber == 2");

        // Two tracked documents and the orphan; the repeated call finds nothing left to delete.
        Assert.Equal(3, gateway.DeleteExpressions.Count);
    }

    [Fact]
    public async Task SweepsMoreOrphansThanOnePage()
    {
        using FakeMilvusGateway gateway = RowStoringMilvusGateway.Create();
        using LectioMilvusVectorStore store = Store(gateway);
        KnowledgeBaseScenario scenario = new(store, "chunks");
        await scenario.SeedAsync();
        await scenario.UpsertOrphansAsync(1200);

        await scenario.Ingestion.DeleteKnowledgeBaseAsync(KnowledgeBaseScenario.Deleted);

        await scenario.AssertOnlyKeptRemainsAsync();
    }

    [Theory]
    [InlineData(1)] // first tracked document
    [InlineData(2)] // second tracked document
    [InlineData(3)] // orphan sweep
    public async Task RepeatedCallCompletesAnInterruptedDeletion(int failingDelete)
    {
        using FakeMilvusGateway gateway = RowStoringMilvusGateway.Create();
        using LectioMilvusVectorStore store = Store(gateway);
        KnowledgeBaseScenario scenario = new(store, "chunks");
        await scenario.SeedAsync();

        int deletes = 0;
        gateway.OnCall = (name, _) => name == "delete" && ++deletes == failingDelete
            ? Task.FromException(new RpcException(new Status(StatusCode.Unavailable, "down")))
            : Task.CompletedTask;

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => scenario.Ingestion.DeleteKnowledgeBaseAsync(KnowledgeBaseScenario.Deleted));
        Assert.Equal(LectioErrorCodes.VectorStoreUnavailable, ex.Code);
        Assert.True(ex.IsTransient);
        Assert.Equal(LectioStage.Deleting, ex.Stage);
        Assert.Equal(failingDelete - 1, gateway.DeleteExpressions.Count);

        await scenario.Ingestion.DeleteKnowledgeBaseAsync(KnowledgeBaseScenario.Deleted);
        await scenario.AssertOnlyKeptRemainsAsync();
    }

    private static LectioMilvusVectorStore Store(FakeMilvusGateway gateway) =>
        new(new MilvusVectorStoreOptions { Host = "localhost" }, () => gateway);
}
