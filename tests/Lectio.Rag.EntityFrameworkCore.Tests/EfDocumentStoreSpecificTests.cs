using Lectio.Rag.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lectio.Rag.EntityFrameworkCore.Tests;

public sealed class EfDocumentStoreSpecificTests
{
    private static long Count(SqliteConnection c, string table)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task ListSections_DoesNotTransferSectionContent()
    {
        using SqliteHarness h = new();
        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0), Sec("d1", 1)], ["a"]);
        int before = h.Commands.Count;

        Assert.Equal(2, (await h.Store.ListSectionsAsync("d1")).Count);

        string sql = Assert.Single(h.Commands.Skip(before));
        Assert.Contains("\"Content\"", sql, StringComparison.Ordinal);
        string withoutLength = System.Text.RegularExpressions.Regex.Replace(
            sql, @"length\([^)]*\)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        Assert.DoesNotContain("\"Content\"", withoutLength, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upsert_Twice_LeavesNoRowResidue()
    {
        using SqliteHarness h = new();
        await h.Store.UpsertDocumentAsync(
            DocumentStoreContractTests_Doc("d1"),
            [Sec("d1", 0), Sec("d1", 1), Sec("d1", 2)],
            ["a", "b", "c"]);
        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0)], ["a"]);

        Assert.Equal(1, Count(h.Connection, "lectio_documents"));
        Assert.Equal(1, Count(h.Connection, "lectio_sections"));
        Assert.Equal(1, Count(h.Connection, "lectio_chunks"));
    }

    [Fact]
    public async Task Upsert_FailingMidTransaction_RollsBackAndKeepsPreviousData()
    {
        using SqliteHarness h = new();
        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0), Sec("d1", 1)], ["a", "b"]);

        h.Failure.FailNextSave = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0)], ["z"]));

        Assert.Equal(1, Count(h.Connection, "lectio_documents"));
        Assert.Equal(2, Count(h.Connection, "lectio_sections"));
        Assert.Equal(["a", "b"], await h.Store.GetChunkIdsByDocumentAsync("d1"));
    }

    [Fact]
    public async Task Upsert_FailingForNewDocument_LeavesNothing()
    {
        using SqliteHarness h = new();
        h.Failure.FailNextSave = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0)], ["z"]));

        Assert.Equal(0, Count(h.Connection, "lectio_documents"));
        Assert.Equal(0, Count(h.Connection, "lectio_sections"));
        Assert.Equal(0, Count(h.Connection, "lectio_chunks"));
    }

    [Fact]
    public async Task DuplicateSectionIndexes_AreRejected()
    {
        using SqliteHarness h = new();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0), Sec("d1", 0)], []));
    }

    [Fact]
    public async Task SchemaAndPrefix_AreAppliedToModel()
    {
        using SqliteHarness h = new(new TestModelOptions(Schema: "docs", Prefix: "x_"));
        using IServiceScope scope = h.Services.CreateScope();
        TestDbContext ctx = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        Assert.Equal("x_documents", ctx.Model.FindEntityType(typeof(LectioDocumentEntity))!.GetTableName());
        Assert.Equal("x_sections", ctx.Model.FindEntityType(typeof(LectioSectionEntity))!.GetTableName());
        Assert.Equal("x_chunks", ctx.Model.FindEntityType(typeof(LectioChunkEntity))!.GetTableName());
        Assert.All(
            new[] { typeof(LectioDocumentEntity), typeof(LectioSectionEntity), typeof(LectioChunkEntity) },
            t => Assert.Equal("docs", ctx.Model.FindEntityType(t)!.GetSchema()));
    }

    [Fact]
    public void DefaultModel_UsesLectioPrefixAndNoSchema()
    {
        using SqliteHarness h = new();
        using IServiceScope scope = h.Services.CreateScope();
        TestDbContext ctx = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        Assert.Equal("lectio_documents", ctx.Model.FindEntityType(typeof(LectioDocumentEntity))!.GetTableName());
        Assert.Null(ctx.Model.FindEntityType(typeof(LectioDocumentEntity))!.GetSchema());
    }

    [Fact]
    public async Task Store_DoesNotTouchCallerChangeTracker_OrFlushPendingChanges()
    {
        using SqliteHarness h = new();
        using IServiceScope scope = h.Services.CreateScope();
        TestDbContext callerCtx = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        callerCtx.Documents.Add(new LectioDocumentEntity { DocumentId = "pending", KnowledgeBaseId = "kb", FileName = "f", FileExtension = ".pdf" });

        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [], []);
        _ = await h.Store.GetDocumentAsync("d1");

        Assert.Single(callerCtx.ChangeTracker.Entries());
        Assert.Null(await h.Store.GetDocumentAsync("pending"));
    }

    [Fact]
    public void Store_IsRegisteredAsSingleton()
    {
        using SqliteHarness h = new();
        Assert.Same(h.Store, h.Services.GetRequiredService<IDocumentStore>());
        Assert.IsType<EfDocumentStore<TestDbContext>>(h.Store);
    }

    [Fact]
    public async Task ConcurrentUpserts_OfDifferentDocuments_Succeed()
    {
        using SqliteHarness h = new();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d" + i), [Sec("d" + i, 0)], ["c" + i])));
        Assert.Equal(8, (await h.Store.ListDocumentsAsync("kb")).Count);
    }

    [Fact]
    public async Task Upsert_WithRetryingExecutionStrategy_RetriesCleanlyWithoutDuplicates()
    {
        using SqliteHarness h = new(retry: true);
        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0), Sec("d1", 1)], ["old"]);

        h.Failure.Transient = true;
        h.Failure.FailNextSave = true;
        await h.Store.UpsertDocumentAsync(DocumentStoreContractTests_Doc("d1"), [Sec("d1", 0)], ["a", "b"]);

        Assert.False(h.Failure.FailNextSave);
        Assert.Equal(1, Count(h.Connection, "lectio_documents"));
        Assert.Equal(1, Count(h.Connection, "lectio_sections"));
        Assert.Equal(["a", "b"], await h.Store.GetChunkIdsByDocumentAsync("d1"));

        h.Failure.FailNextSave = true;
        Assert.Equal(1, await h.Store.DeleteKnowledgeBaseAsync("kb"));
    }

    [Fact]
    public void Model_HasNoMaxLengthOnFreeTextColumns()
    {
        using SqliteHarness h = new();
        using IServiceScope scope = h.Services.CreateScope();
        TestDbContext ctx = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        void NoMax<T>(params string[] names)
        {
            foreach (string n in names)
            {
                Assert.Null(ctx.Model.FindEntityType(typeof(T))!.FindProperty(n)!.GetMaxLength());
            }
        }

        NoMax<LectioDocumentEntity>("FileName", "FileExtension", "MetadataJson", "WarningsJson");
        NoMax<LectioSectionEntity>("Title", "PageOrSheetKey", "SheetName", "Content", "HeadingPathJson", "MetadataJson");
        Assert.Equal(256, ctx.Model.FindEntityType(typeof(LectioDocumentEntity))!.FindProperty("KnowledgeBaseId")!.GetMaxLength());
    }

    [Fact]
    public async Task Upsert_StripsNulCharactersFromFreeTextOnly()
    {
        using SqliteHarness h = new();
        await h.Store.UpsertDocumentAsync(
            DocumentStoreContractTests_Doc("d1") with { FileName = "a\0b.pdf", FileExtension = ".p\0df", Metadata = new Dictionary<string, string> { ["k"] = "v\0w" } },
            [new StoredSectionRecord
            {
                DocumentId = "d1",
                SectionIndex = 0,
                PageOrSheetKey = "k\01",
                Title = "ti\0tle",
                SheetName = "sh\0eet",
                Content = "he\0llo",
                HeadingPath = ["h\0"],
            }],
            []);

        StoredDocumentRecord doc = (await h.Store.GetDocumentAsync("d1"))!;
        Assert.Equal("ab.pdf", doc.FileName);
        Assert.Equal(".pdf", doc.FileExtension);
        Assert.Equal("v\0w", doc.Metadata["k"]);

        StoredSectionRecord sec = (await h.Store.GetSectionAsync("d1", "k1"))!;
        Assert.Equal("hello", sec.Content);
        Assert.Equal("title", sec.Title);
        Assert.Equal("sheet", sec.SheetName);
        Assert.Equal(["h\0"], sec.HeadingPath);
    }

    private static StoredDocumentRecord DocumentStoreContractTests_Doc(string id) => new()
    {
        DocumentId = id,
        KnowledgeBaseId = "kb",
        FileName = id,
        FileExtension = ".pdf",
        DocumentKind = Lectio.Abstractions.DocumentKind.Pdf,
        ChunkCount = 1,
    };

    private static StoredSectionRecord Sec(string doc, int i) => new()
    {
        DocumentId = doc,
        SectionIndex = i,
        PageOrSheetKey = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        Content = "x",
    };
}
