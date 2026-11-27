using System.Collections.Immutable;
using Lectio.Abstractions;
using Lectio.Mcp;

namespace Lectio.Mcp.Tests;

internal sealed class MockRagQueryProvider : IRagQueryProvider
{
    public RagSearchRequest? LastSearchRequest { get; private set; }

    public Task<RagSearchResult> SearchAsync(RagSearchRequest request, CancellationToken cancellationToken = default)
    {
        LastSearchRequest = request;

        var hits = new List<RagSearchHit>
        {
            new()
            {
                DocumentId = "doc-fin-2025",
                FileName = "2025年度財務報告.xlsx",
                Score = 0.94,
                Content = "2025年第三季營收成長 18.5%，主要受惠於企業雲端服務需求。",
                ContextHeader = "[2025年度財務報告.xlsx > 營收表]",
                Source = new ChunkSourceMetadata
                {
                    FileName = "2025年度財務報告.xlsx",
                    DocumentKind = DocumentKind.Excel,
                    SheetName = "營收表",
                    RowStart = 2,
                    RowEnd = 12,
                    HeadingPath = ["財務總覽", "季度營收"]
                }
            }
        };

        return Task.FromResult(new RagSearchResult
        {
            Query = request.Query,
            TotalCount = hits.Count,
            Hits = hits
        });
    }

    public Task<DocumentSectionDetail?> GetDocumentSectionAsync(
        string documentId,
        string pageOrSheet,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(documentId, "doc-fin-2025", StringComparison.Ordinal) &&
            string.Equals(pageOrSheet, "營收表", StringComparison.Ordinal))
        {
            return Task.FromResult<DocumentSectionDetail?>(new DocumentSectionDetail
            {
                DocumentId = "doc-fin-2025",
                FileName = "2025年度財務報告.xlsx",
                PageOrSheet = "營收表",
                Title = "年度各季營收明細",
                Content = "| 季度 | 營收(百萬) |\n| --- | --- |\n| Q3 | 1,250 |",
                HeadingPath = ["財務總覽", "季度營收"],
                Metadata = ImmutableDictionary<string, string>.Empty.Add("department", "財務部")
            });
        }

        return Task.FromResult<DocumentSectionDetail?>(null);
    }

    public Task<IReadOnlyList<KnowledgeBaseInfo>> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<KnowledgeBaseInfo> list =
        [
            new KnowledgeBaseInfo
            {
                Id = "kb-finance",
                Name = "企業財務知識庫",
                Description = "收錄年度財報、季度簡報與預算明細。",
                DocumentCount = 42,
                UpdatedAt = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero)
            },
            new KnowledgeBaseInfo
            {
                Id = "kb-sop",
                Name = "內部作業規範",
                Description = "資訊安全與研發流程標準作業程序。",
                DocumentCount = 15
            }
        ];

        return Task.FromResult(list);
    }
}
