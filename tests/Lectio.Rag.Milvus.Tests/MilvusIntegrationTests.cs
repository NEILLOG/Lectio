using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;

namespace Lectio.Rag.Milvus.Tests;

/// <summary>Runs only when the environment variable names a server (<c>http(s)://host:port</c> or <c>host:port</c>).</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class MilvusFactAttribute : FactAttribute
{
    public MilvusFactAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"{variable} is not set.";
        }
    }
}

public sealed class MilvusIntegrationTests
{
    private const string Milvus24 = "LECTIO_TEST_MILVUS_2_4";
    private const string Milvus26 = "LECTIO_TEST_MILVUS_2_6";

    [MilvusFact(Milvus24)]
    public Task Milvus24_FullLifecycle() => RunLifecycleAsync(Milvus24);

    [MilvusFact(Milvus26)]
    public Task Milvus26_FullLifecycle() => RunLifecycleAsync(Milvus26);

    [MilvusFact(Milvus24)]
    public Task Milvus24_DeletesOneKnowledgeBase() => RunKnowledgeBaseDeletionAsync(Milvus24);

    [MilvusFact(Milvus26)]
    public Task Milvus26_DeletesOneKnowledgeBase() => RunKnowledgeBaseDeletionAsync(Milvus26);

    private static async Task RunKnowledgeBaseDeletionAsync(string variable)
    {
        using LectioMilvusVectorStore store = Connect(variable);
        string name = $"lectio_test_{Guid.NewGuid():N}";
        try
        {
            await new KnowledgeBaseScenario(store, name).RunAsync();
        }
        finally
        {
            await store.EnsureCollectionDeletedAsync(name);
        }
    }

    private static LectioMilvusVectorStore Connect(string variable)
    {
        string address = Environment.GetEnvironmentVariable(variable)!.Trim();
        Uri uri = new(address.Contains("://", StringComparison.Ordinal) ? address : $"http://{address}");
        return new LectioMilvusVectorStore(new MilvusVectorStoreOptions
        {
            Host = uri.Host,
            Port = uri.Port,
            UseSsl = uri.Scheme == Uri.UriSchemeHttps,
            Token = Environment.GetEnvironmentVariable("LECTIO_TEST_MILVUS_TOKEN"),
        });
    }

    private static async Task RunLifecycleAsync(string variable)
    {
        using LectioMilvusVectorStore store = Connect(variable);

        string name = $"lectio_test_{Guid.NewGuid():N}";
        VectorStoreCollection<string, LectioVectorRecord> collection = store.GetCollection<string, LectioVectorRecord>(
            name, LectioVectorRecord.CreateCollectionDefinition(4));
        try
        {
            Assert.False(await collection.CollectionExistsAsync());
            await collection.EnsureCollectionExistsAsync();
            await collection.EnsureCollectionExistsAsync();
            Assert.Contains(name, await store.ListCollectionNamesAsync().ToListAsync());
            Assert.Empty(await Search(_ => true));

            // Quotes, backslashes, controls, and a supplementary-plane Han character exercise literal escaping.
            string oddKb = "kb \"2\" \\ it's\n中文\U00020000";
            LectioVectorRecord a = Create("a", "kb1", "Pdf", [1, 0, 0, 0]);
            LectioVectorRecord b = Create("b", "kb1", "Word", [0, 1, 0, 0]);
            LectioVectorRecord c = Create("c", oddKb, "Pdf", [1, 0, 0, 0]);
            a.PageNumber = 3;
            a.SheetName = "";
            a.HeadingPath = ["第一章", "\"節\""];
            a.SectionIndex = 2;
            await collection.UpsertAsync([a, b, c]);

            List<VectorSearchResult<LectioVectorRecord>> hits = await Search(r => r.KnowledgeBaseId == "kb1");
            Assert.Equal(["a:0", "b:0"], hits.Select(h => h.Record.Id));
            Assert.Equal(1, hits[0].Score!.Value, 3);
            Assert.Equal(0, hits[1].Score!.Value, 3);
            Assert.Equal(2, hits[0].Record.SectionIndex);
            Assert.Null(hits[1].Record.SectionIndex);
            Assert.Equal(["c:0"], (await Search(r => r.KnowledgeBaseId == oddKb)).Select(h => h.Record.Id));

            string[] kinds = ["Word", "Excel"];
            Assert.Equal(["b:0"], (await Search(r => r.KnowledgeBaseId == "kb1" && kinds.Contains(r.DocumentKind))).Select(h => h.Record.Id));
            Assert.Equal(["a:0"], (await Search(r => r.PageNumber == 3)).Select(h => h.Record.Id));
            Assert.Equal(2, (await Search(r => r.PageNumber == null)).Count);
            Assert.Equal(["a:0"], (await Search(r => r.SheetName == "")).Select(h => h.Record.Id));
            Assert.Equal(3, await collection.GetAsync(_ => true, 10).CountAsync());

            MilvusRecordMapperTests.AssertSame(a, (await collection.GetAsync("a:0", new() { IncludeVectors = true }))!);

            a.Content = "updated";
            await collection.UpsertAsync(a);
            Assert.Equal("updated", (await collection.GetAsync("a:0"))!.Content);

            await collection.DeleteAsync(["a:0", "b:0"]);
            Assert.Empty(await Search(r => r.KnowledgeBaseId == "kb1"));
            Assert.Single(await Search(r => r.KnowledgeBaseId == oddKb));
        }
        finally
        {
            await store.EnsureCollectionDeletedAsync(name);
        }

        Assert.False(await collection.CollectionExistsAsync());

        async Task<List<VectorSearchResult<LectioVectorRecord>>> Search(
            System.Linq.Expressions.Expression<Func<LectioVectorRecord, bool>> filter) =>
            await collection.SearchAsync(new float[] { 1, 0, 0, 0 }, 10, new() { Filter = filter }).ToListAsync();
    }

    private static LectioVectorRecord Create(string documentId, string knowledgeBaseId, string kind, float[] vector) => new()
    {
        Id = LectioVectorRecord.FormatRecordId(documentId, 0),
        DocumentId = documentId,
        KnowledgeBaseId = knowledgeBaseId,
        FileName = "file",
        DocumentKind = kind,
        Content = $"content {documentId}",
        Vector = vector,
    };
}
