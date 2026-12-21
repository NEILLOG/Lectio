using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Xunit;

namespace Lectio.Rag.EntityFrameworkCore.Tests;

/// <summary>Contract every <see cref="IDocumentStore"/> implementation must satisfy.</summary>
public abstract class DocumentStoreContractTests
{
    protected static readonly DateTimeOffset T1 = new(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
    protected static readonly DateTimeOffset T2 = new(2026, 1, 12, 9, 30, 0, TimeSpan.Zero);

    protected abstract IDocumentStore Store { get; }

    protected static StoredDocumentRecord Doc(string id, string kb, DateTimeOffset? updated = null, int chunks = 1) => new()
    {
        DocumentId = id,
        KnowledgeBaseId = kb,
        FileName = id + ".pdf",
        FileExtension = ".pdf",
        DocumentKind = DocumentKind.Pdf,
        ChunkCount = chunks,
        CreatedAt = T1,
        UpdatedAt = updated ?? T1,
    };

    protected static StoredSectionRecord Section(string doc, int index, string key, string content = "c", int? page = null, string? sheet = null) => new()
    {
        DocumentId = doc,
        SectionIndex = index,
        PageOrSheetKey = key,
        PageNumber = page,
        SheetName = sheet,
        Content = content,
    };

    [Fact]
    public async Task Upsert_RoundTripsAllFields()
    {
        StoredDocumentRecord doc = Doc("d1", "kb") with
        {
            ContentHash = "abc",
            Metadata = new Dictionary<string, string> { ["author"] = "x", ["中文"] = "值\"\\" },
            Warnings = ["w1", "w2"],
            CreatedAt = T1,
            UpdatedAt = T2,
        };
        StoredSectionRecord sec = new()
        {
            DocumentId = "d1",
            SectionIndex = 0,
            PageOrSheetKey = "1",
            Title = "T",
            HeadingPath = ["A", "B"],
            PageNumber = 1,
            SlideNumber = 2,
            SheetName = "S",
            Content = "body",
            Metadata = new Dictionary<string, string> { ["k"] = "v" },
        };

        await Store.UpsertDocumentAsync(doc, [sec], ["d1:0", "d1:1"]);

        StoredDocumentRecord? got = await Store.GetDocumentAsync("d1");
        Assert.NotNull(got);
        Assert.Equal("kb", got.KnowledgeBaseId);
        Assert.Equal("abc", got.ContentHash);
        Assert.Equal(DocumentKind.Pdf, got.DocumentKind);
        Assert.Equal(T1, got.CreatedAt);
        Assert.Equal(T2, got.UpdatedAt);
        Assert.Equal(TimeSpan.Zero, got.UpdatedAt.Offset);
        Assert.Equal("值\"\\", got.Metadata["中文"]);
        Assert.Equal(["w1", "w2"], got.Warnings);

        StoredSectionRecord? gotSec = await Store.GetSectionAsync("d1", "1");
        Assert.NotNull(gotSec);
        Assert.Equal("T", gotSec.Title);
        Assert.Equal(["A", "B"], gotSec.HeadingPath);
        Assert.Equal(1, gotSec.PageNumber);
        Assert.Equal(2, gotSec.SlideNumber);
        Assert.Equal("S", gotSec.SheetName);
        Assert.Equal("body", gotSec.Content);
        Assert.Equal("v", gotSec.Metadata["k"]);
        Assert.Equal(["d1:0", "d1:1"], await Store.GetChunkIdsByDocumentAsync("d1"));
    }

    [Fact]
    public async Task Get_UnknownDocument_ReturnsNullOrEmpty()
    {
        Assert.Null(await Store.GetDocumentAsync("nope"));
        Assert.Null(await Store.GetSectionAsync("nope", "1"));
        Assert.Empty(await Store.GetChunkIdsByDocumentAsync("nope"));
    }

    [Fact]
    public async Task Upsert_Twice_ReplacesEverythingWithoutResidue()
    {
        await Store.UpsertDocumentAsync(
            Doc("d1", "kb", chunks: 3),
            [Section("d1", 0, "1", "old0", page: 1), Section("d1", 1, "2", "old1", page: 2), Section("d1", 2, "Revenue", "old2", sheet: "Revenue")],
            ["d1:0", "d1:1", "d1:2"]);

        await Store.UpsertDocumentAsync(
            Doc("d1", "kb", chunks: 1),
            [Section("d1", 0, "1", "new0", page: 1)],
            ["d1:0"]);

        Assert.Equal(["d1:0"], await Store.GetChunkIdsByDocumentAsync("d1"));
        Assert.Equal("new0", (await Store.GetSectionAsync("d1", "1"))!.Content);
        Assert.Null(await Store.GetSectionAsync("d1", "2"));
        Assert.Null(await Store.GetSectionAsync("d1", "Revenue"));
        Assert.Equal(1, (await Store.GetDocumentAsync("d1"))!.ChunkCount);
        Assert.Single(await Store.ListDocumentsAsync("kb"));
    }

    [Fact]
    public async Task Upsert_MovesDocumentBetweenKnowledgeBases()
    {
        await Store.UpsertDocumentAsync(Doc("d1", "kb1"), [], ["d1:0"]);
        await Store.UpsertDocumentAsync(Doc("d1", "kb2"), [], ["d1:0"]);

        Assert.Empty(await Store.ListDocumentsAsync("kb1"));
        Assert.Single(await Store.ListDocumentsAsync("kb2"));
    }

    [Fact]
    public async Task GetSection_MatchesKeyCaseInsensitivelyAndNumerically()
    {
        await Store.UpsertDocumentAsync(
            Doc("d1", "kb"),
            [
                Section("d1", 0, "Revenue", "rev", sheet: "Revenue"),
                Section("d1", 1, "slide-x", "slide", page: null) with { SlideNumber = 7 },
                Section("d1", 2, "p3", "page", page: 3),
            ],
            []);

        Assert.Equal("rev", (await Store.GetSectionAsync("d1", "revenue"))!.Content);
        Assert.Equal("rev", (await Store.GetSectionAsync("d1", "  REVENUE  "))!.Content);
        Assert.Equal("slide", (await Store.GetSectionAsync("d1", "7"))!.Content);
        Assert.Equal("page", (await Store.GetSectionAsync("d1", "03"))!.Content);
        Assert.Null(await Store.GetSectionAsync("d1", "99"));
    }

    [Fact]
    public async Task Delete_RemovesDocumentSectionsAndChunks_AndIsIdempotent()
    {
        await Store.UpsertDocumentAsync(Doc("d1", "kb"), [Section("d1", 0, "1")], ["d1:0"]);
        await Store.UpsertDocumentAsync(Doc("d2", "kb"), [Section("d2", 0, "1")], ["d2:0"]);

        await Store.DeleteDocumentAsync("d1");
        await Store.DeleteDocumentAsync("d1");

        Assert.Null(await Store.GetDocumentAsync("d1"));
        Assert.Null(await Store.GetSectionAsync("d1", "1"));
        Assert.Empty(await Store.GetChunkIdsByDocumentAsync("d1"));
        Assert.NotNull(await Store.GetSectionAsync("d2", "1"));
        Assert.Equal(["d2:0"], await Store.GetChunkIdsByDocumentAsync("d2"));
    }

    [Fact]
    public async Task ListKnowledgeBases_SummarizesCountsAndLatestUpdate()
    {
        await Store.UpsertDocumentAsync(Doc("a1", "alpha", T1), [], []);
        await Store.UpsertDocumentAsync(Doc("a2", "alpha", T2), [], []);
        await Store.UpsertDocumentAsync(Doc("b1", "beta", T1), [], []);

        IReadOnlyList<StoredKnowledgeBaseSummary> kbs = await Store.ListKnowledgeBasesAsync();

        Assert.Equal(["alpha", "beta"], kbs.Select(k => k.Id));
        Assert.Equal(2, kbs[0].DocumentCount);
        Assert.Equal(T2, kbs[0].UpdatedAt);
        Assert.Equal(T1, kbs[1].UpdatedAt);
    }

    [Fact]
    public async Task ListDocuments_PagesInDocumentIdOrderAndIsolatesKnowledgeBases()
    {
        foreach (string id in new[] { "d3", "d1", "d5", "d2", "d4" })
        {
            await Store.UpsertDocumentAsync(Doc(id, "kb"), [], []);
        }

        await Store.UpsertDocumentAsync(Doc("other", "kb2"), [], []);

        Assert.Equal(["d1", "d2"], (await Store.ListDocumentsAsync("kb", 0, 2)).Select(d => d.DocumentId));
        Assert.Equal(["d3", "d4"], (await Store.ListDocumentsAsync("kb", 2, 2)).Select(d => d.DocumentId));
        Assert.Equal(["d5"], (await Store.ListDocumentsAsync("kb", 4, 2)).Select(d => d.DocumentId));
        Assert.Empty(await Store.ListDocumentsAsync("kb", 10, 2));
        Assert.Empty(await Store.ListDocumentsAsync("missing"));
        Assert.Equal(["other"], (await Store.ListDocumentsAsync("kb2")).Select(d => d.DocumentId));
    }

    [Fact]
    public async Task DeleteKnowledgeBase_RemovesOnlyThatKnowledgeBase()
    {
        await Store.UpsertDocumentAsync(Doc("a1", "alpha"), [Section("a1", 0, "1")], ["a1:0"]);
        await Store.UpsertDocumentAsync(Doc("a2", "alpha"), [Section("a2", 0, "1")], ["a2:0"]);
        await Store.UpsertDocumentAsync(Doc("b1", "beta"), [Section("b1", 0, "1")], ["b1:0"]);

        Assert.Equal(2, await Store.DeleteKnowledgeBaseAsync("alpha"));
        Assert.Equal(0, await Store.DeleteKnowledgeBaseAsync("alpha"));
        Assert.Equal(0, await Store.DeleteKnowledgeBaseAsync("unknown"));

        Assert.Empty(await Store.ListDocumentsAsync("alpha"));
        Assert.Null(await Store.GetDocumentAsync("a1"));
        Assert.Null(await Store.GetSectionAsync("a2", "1"));
        Assert.Empty(await Store.GetChunkIdsByDocumentAsync("a1"));
        Assert.NotNull(await Store.GetDocumentAsync("b1"));
        Assert.NotNull(await Store.GetSectionAsync("b1", "1"));
        Assert.Equal(["b1:0"], await Store.GetChunkIdsByDocumentAsync("b1"));
        Assert.Equal(["beta"], (await Store.ListKnowledgeBasesAsync()).Select(k => k.Id));
    }

    [Fact]
    public async Task InvalidArguments_Throw()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Store.UpsertDocumentAsync(null!, [], []));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Store.UpsertDocumentAsync(Doc("d", "kb"), null!, []));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Store.UpsertDocumentAsync(Doc("d", "kb"), [], null!));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.UpsertDocumentAsync(Doc(" ", "kb"), [], []));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.GetDocumentAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.GetSectionAsync("d", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.DeleteDocumentAsync(""));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.GetChunkIdsByDocumentAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.ListDocumentsAsync(" "));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store.ListDocumentsAsync("kb", -1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store.ListDocumentsAsync("kb", 0, 0));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.DeleteKnowledgeBaseAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.ListSectionsAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.GetSectionByIndexAsync(" ", 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store.GetSectionByIndexAsync("d", -1));
    }

    [Fact]
    public async Task ListSections_ReturnsSummariesInIndexOrderWithoutContent()
    {
        // Inserted out of order, with two sections sharing a title and heading path.
        StoredSectionRecord first = Section("d1", 0, "1", "第一段內容") with { Title = "概要", HeadingPath = ["手冊", "概要"] };
        StoredSectionRecord second = Section("d1", 1, "2", "x") with { Title = "流程", HeadingPath = ["手冊", "流程"] };
        StoredSectionRecord third = Section("d1", 2, "3", "second summary body") with { Title = "概要", HeadingPath = ["手冊", "概要"] };
        StoredSectionRecord sheet = Section("d1", 3, "Revenue", "rows", sheet: "Revenue") with { SlideNumber = 4, PageNumber = 9 };
        await Store.UpsertDocumentAsync(Doc("d1", "kb"), [sheet, third, first, second], ["d1:0"]);
        await Store.UpsertDocumentAsync(Doc("d2", "kb"), [Section("d2", 0, "1", "other")], ["d2:0"]);

        IReadOnlyList<StoredSectionSummary> sections = await Store.ListSectionsAsync("d1");

        Assert.Equal([0, 1, 2, 3], sections.Select(s => s.SectionIndex));
        Assert.Equal(new StoredSectionSummary
        {
            SectionIndex = 2,
            PageOrSheetKey = "3",
            Title = "概要",
            ContentLength = "second summary body".Length,
        }, sections[2] with { HeadingPath = [] });
        Assert.Equal(["手冊", "概要"], sections[2].HeadingPath);
        Assert.Equal(5, sections[0].ContentLength);
        Assert.Equal(("Revenue", "Revenue", 9, 4), (sections[3].PageOrSheetKey, sections[3].SheetName, sections[3].PageNumber, sections[3].SlideNumber));
    }

    [Fact]
    public async Task ListSections_UnknownDocument_ReturnsEmpty()
    {
        Assert.Empty(await Store.ListSectionsAsync("missing"));
        await Store.UpsertDocumentAsync(Doc("d1", "kb"), [], ["d1:0"]);
        Assert.Empty(await Store.ListSectionsAsync("d1"));
    }

    [Fact]
    public async Task GetSectionByIndex_ReturnsThatSectionEvenWhenTitlesRepeat()
    {
        StoredSectionRecord first = Section("d1", 0, "1", "first") with { Title = "Same", HeadingPath = ["Same"] };
        StoredSectionRecord second = Section("d1", 1, "2", "second") with { Title = "Same", HeadingPath = ["Same"] };
        await Store.UpsertDocumentAsync(Doc("d1", "kb"), [first, second], ["d1:0", "d1:1"]);

        StoredSectionRecord? found = await Store.GetSectionByIndexAsync("d1", 1);
        Assert.NotNull(found);
        Assert.Equal(("d1", 1, "2", "second", "Same"), (found.DocumentId, found.SectionIndex, found.PageOrSheetKey, found.Content, found.Title));
        Assert.Equal(["Same"], found.HeadingPath);

        Assert.Null(await Store.GetSectionByIndexAsync("d1", 2));
        Assert.Null(await Store.GetSectionByIndexAsync("missing", 0));

        await Store.DeleteDocumentAsync("d1");
        Assert.Null(await Store.GetSectionByIndexAsync("d1", 0));
        Assert.Empty(await Store.ListSectionsAsync("d1"));
    }

    [Fact]
    public async Task CancelledToken_Throws()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.GetDocumentAsync("d", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.DeleteKnowledgeBaseAsync("kb", cts.Token));
    }
}
