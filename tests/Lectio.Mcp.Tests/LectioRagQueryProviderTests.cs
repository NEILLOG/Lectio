using System.Collections.Frozen;
using System.Collections.Immutable;
using Lectio.Abstractions;
using Lectio.Rag.Abstractions;
using Xunit;

namespace Lectio.Mcp.Tests;

public sealed class LectioRagQueryProviderTests
{
    [Fact]
    public void Constructor_NullArguments_ThrowsArgumentNullException()
    {
        var retrieval = new StubRetrievalPipeline();
        var store = new StubDocumentStore();

        Assert.Throws<ArgumentNullException>(() => new LectioRagQueryProvider(null!, store));
        Assert.Throws<ArgumentNullException>(() => new LectioRagQueryProvider(retrieval, null!));
    }

    [Fact]
    public async Task SearchAsync_ValidRequest_MapsRetrievalRequestAndHitsCorrectly()
    {
        var source = new ChunkSourceMetadata
        {
            FileName = "財務報告.xlsx",
            DocumentKind = DocumentKind.Excel,
            SheetName = "營收表",
            RowStart = 2,
            RowEnd = 10,
            HeadingPath = ["年度報告", "營收明細"],
        };

        var retrieval = new StubRetrievalPipeline(req => new RetrievalResult
        {
            Query = req.Query,
            TotalCandidates = 4,
            Reranked = true,
            Hits =
            [
                new RetrievalHit
                {
                    ChunkId = "doc-1:0",
                    DocumentId = "doc-1",
                    KnowledgeBaseId = "kb-fin",
                    FileName = "財務報告.xlsx",
                    Content = "第三季營收成長 20%。",
                    ContextHeader = "[財務報告.xlsx > 營收表]",
                    VectorScore = 0.62,
                    RerankScore = 0.95,
                    FinalScore = 0.95,
                    Source = source,
                },
            ],
        });

        var provider = new LectioRagQueryProvider(retrieval, new StubDocumentStore());
        var filters = new Dictionary<string, string> { ["department"] = "finance" };

        RagSearchResult result = await provider.SearchAsync(new RagSearchRequest
        {
            Query = "第三季營收",
            KnowledgeBaseId = "kb-fin",
            TopK = 3,
            MinScore = 0.5,
            Filters = filters,
        });

        Assert.NotNull(retrieval.LastRequest);
        Assert.Equal("第三季營收", retrieval.LastRequest.Query);
        Assert.Equal("kb-fin", retrieval.LastRequest.KnowledgeBaseId);
        Assert.Equal(3, retrieval.LastRequest.TopK);
        Assert.Equal(0.5, retrieval.LastRequest.MinScore);
        Assert.Equal("finance", retrieval.LastRequest.Filters?["department"]);

        Assert.Equal("第三季營收", result.Query);
        Assert.Equal(1, result.TotalCount);
        RagSearchHit hit = Assert.Single(result.Hits);
        Assert.Equal("doc-1", hit.DocumentId);
        Assert.Equal("財務報告.xlsx", hit.FileName);
        Assert.Equal(0.95, hit.Score);
        Assert.Equal("第三季營收成長 20%。", hit.Content);
        Assert.Equal("[財務報告.xlsx > 營收表]", hit.ContextHeader);
        Assert.Equal(source, hit.Source);
    }

    [Fact]
    public async Task SearchAsync_InvalidArguments_ThrowsExpectedExceptions()
    {
        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), new StubDocumentStore());

        await Assert.ThrowsAsync<ArgumentNullException>(() => provider.SearchAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.SearchAsync(new RagSearchRequest { Query = "   " }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.SearchAsync(new RagSearchRequest { Query = "ok", TopK = 0 }));
    }

    [Fact]
    public async Task GetDocumentSectionAsync_WhenFound_CombinesSectionAndDocumentFileName()
    {
        var store = new StubDocumentStore
        {
            Document = new StoredDocumentRecord
            {
                DocumentId = "doc-excel",
                KnowledgeBaseId = "kb-fin",
                FileName = "2026_revenue.xlsx",
                FileExtension = ".xlsx",
                DocumentKind = DocumentKind.Excel,
                ChunkCount = 2,
            },
            Section = new StoredSectionRecord
            {
                DocumentId = "doc-excel",
                SectionIndex = 0,
                PageOrSheetKey = "RevenueData",
                Title = "營收總表",
                SheetName = "RevenueData",
                HeadingPath = ["財務報表", "營收總表"],
                Content = "| 部門 | 金額 |\n| --- | --- |\n| 雲端 | 1000 |",
                Metadata = new Dictionary<string, string> { ["owner"] = "cfo" }.ToFrozenDictionary(),
            },
        };

        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), store);

        DocumentSectionDetail? detail = await provider.GetDocumentSectionAsync("doc-excel", "RevenueData");

        Assert.NotNull(detail);
        Assert.Equal("doc-excel", detail.DocumentId);
        Assert.Equal("2026_revenue.xlsx", detail.FileName);
        Assert.Equal("RevenueData", detail.PageOrSheet);
        Assert.Equal("營收總表", detail.Title);
        Assert.Contains("1000", detail.Content, StringComparison.Ordinal);
        Assert.Equal(["財務報表", "營收總表"], detail.HeadingPath);
        Assert.Equal("cfo", detail.Metadata["owner"]);
    }

    [Fact]
    public async Task GetDocumentSectionAsync_WhenSectionNotFound_ReturnsNull()
    {
        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), new StubDocumentStore());

        DocumentSectionDetail? detail = await provider.GetDocumentSectionAsync("missing-doc", "1");

        Assert.Null(detail);
    }

    [Fact]
    public async Task GetDocumentSectionAsync_WhenDocumentMetadataMissing_FallsBackFileNameToDocumentId()
    {
        var store = new StubDocumentStore
        {
            Document = null,
            Section = new StoredSectionRecord
            {
                DocumentId = "orphan-doc",
                SectionIndex = 0,
                PageOrSheetKey = "1",
                Content = "Orphan section content",
            },
        };

        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), store);

        DocumentSectionDetail? detail = await provider.GetDocumentSectionAsync("orphan-doc", "1");

        Assert.NotNull(detail);
        Assert.Equal("orphan-doc", detail.FileName);
    }

    [Theory]
    [InlineData("", "1")]
    [InlineData("   ", "1")]
    [InlineData("doc-1", "")]
    [InlineData("doc-1", "   ")]
    public async Task GetDocumentSectionAsync_InvalidArguments_ThrowsArgumentException(string documentId, string pageOrSheet)
    {
        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), new StubDocumentStore());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.GetDocumentSectionAsync(documentId, pageOrSheet));
    }

    [Fact]
    public async Task ListKnowledgeBasesAsync_MapsSummariesToKnowledgeBaseInfo()
    {
        var updatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var store = new StubDocumentStore
        {
            KnowledgeBases =
            [
                new StoredKnowledgeBaseSummary
                {
                    Id = "kb-arch",
                    Name = "系統架構知識庫",
                    Description = "收錄架構規格與部署手冊",
                    DocumentCount = 5,
                    UpdatedAt = updatedAt,
                },
            ],
        };

        var provider = new LectioRagQueryProvider(new StubRetrievalPipeline(), store);

        IReadOnlyList<KnowledgeBaseInfo> result = await provider.ListKnowledgeBasesAsync();

        KnowledgeBaseInfo kb = Assert.Single(result);
        Assert.Equal("kb-arch", kb.Id);
        Assert.Equal("系統架構知識庫", kb.Name);
        Assert.Equal("收錄架構規格與部署手冊", kb.Description);
        Assert.Equal(5, kb.DocumentCount);
        Assert.Equal(updatedAt, kb.UpdatedAt);
    }

    internal sealed class StubRetrievalPipeline : IRetrievalPipeline
    {
        private readonly Func<RetrievalRequest, RetrievalResult>? _handler;

        public StubRetrievalPipeline(Func<RetrievalRequest, RetrievalResult>? handler = null)
        {
            _handler = handler;
        }

        public RetrievalRequest? LastRequest { get; private set; }

        public Task<RetrievalResult> RetrieveAsync(
            RetrievalRequest request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            RetrievalResult result = _handler is not null
                ? _handler(request)
                : new RetrievalResult { Query = request.Query };
            return Task.FromResult(result);
        }
    }

    internal sealed class StubDocumentStore : IDocumentStore
    {
        public StoredDocumentRecord? Document { get; init; }

        public StoredSectionRecord? Section { get; init; }

        public IReadOnlyList<StoredKnowledgeBaseSummary> KnowledgeBases { get; init; } = [];

        public Task UpsertDocumentAsync(
            StoredDocumentRecord document,
            IReadOnlyList<StoredSectionRecord> sections,
            IReadOnlyList<string> chunkIds,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<StoredDocumentRecord?> GetDocumentAsync(
            string documentId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Document is not null && string.Equals(Document.DocumentId, documentId, StringComparison.Ordinal)
                ? Document
                : null);

        public Task<StoredSectionRecord?> GetSectionAsync(
            string documentId,
            string pageOrSheetKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Section is not null &&
                            string.Equals(Section.DocumentId, documentId, StringComparison.Ordinal) &&
                            string.Equals(Section.PageOrSheetKey, pageOrSheetKey, StringComparison.OrdinalIgnoreCase)
                ? Section
                : null);

        public Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(KnowledgeBases);

        public Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(
            string documentId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
