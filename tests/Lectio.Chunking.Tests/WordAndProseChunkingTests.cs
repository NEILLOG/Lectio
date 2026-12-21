using Lectio.Abstractions;
using Lectio.Chunking;
using Xunit;

namespace Lectio.Chunking.Tests;

public sealed class WordAndProseChunkingTests
{
    [Fact]
    public void Chunk_MultiLevelHeadingWordDocument_InheritsHeadingPathAndIsolatesOverlap()
    {
        var doc = new ParsedDocument
        {
            FileName = "系統設計書.docx",
            FileExtension = ".docx",
            DocumentKind = DocumentKind.Word,
            Sections =
            [
                new DocumentSection
                {
                    Blocks =
                    [
                        new HeadingBlock(1, "第3章 資料庫"),
                        new HeadingBlock(2, "索引策略"),
                        new ParagraphBlock("第一段詳細描述 B-Tree 索引的儲存結構與葉節點配置方式。第二句說明複合索引的最左前綴匹配原則與查詢最佳化效果。"),
                        new ParagraphBlock("第三句討論覆蓋索引如何減少回表查詢次數以提升高並發讀取效能。第四句補充寫入放大與索引維護成本的權衡策略。"),
                        new HeadingBlock(2, "分片設計"),
                        new ParagraphBlock("CHAPTER_TWO_UNIQUE_MARKER 採用一致性雜湊進行水平分片。"),
                    ],
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var options = new ChunkOptions
        {
            MaxTokens = 120,
            OverlapTokens = 45,
        };

        var chunks = chunker.Chunk(doc, options);

        // Expect multiple chunks under "索引策略" and at least 1 separate chunk under "分片設計"
        var indexChunks = chunks.Where(c => c.Source.HeadingPath.SequenceEqual(["第3章 資料庫", "索引策略"])).ToList();
        var shardChunks = chunks.Where(c => c.Source.HeadingPath.SequenceEqual(["第3章 資料庫", "分片設計"])).ToList();

        Assert.True(indexChunks.Count >= 2, $"Expected >= 2 chunks for 索引策略, got {indexChunks.Count}");
        Assert.Single(shardChunks);

        // ContextHeader verification
        Assert.All(indexChunks, c =>
        {
            Assert.Equal("[系統設計書.docx > 第3章 資料庫 > 索引策略]", c.ContextHeader);
            Assert.StartsWith("[系統設計書.docx > 第3章 資料庫 > 索引策略]\n", c.Content, StringComparison.Ordinal);
        });

        Assert.Equal("[系統設計書.docx > 第3章 資料庫 > 分片設計]", shardChunks[0].ContextHeader);

        // Overlap must exist within the same heading ("索引策略")
        Assert.Contains("最左前綴匹配原則", indexChunks[0].Content, StringComparison.Ordinal);
        Assert.Contains("最左前綴匹配原則", indexChunks[1].Content, StringComparison.Ordinal);

        // Overlap must NOT leak across heading boundary into "分片設計"
        Assert.DoesNotContain("回表查詢", shardChunks[0].Content, StringComparison.Ordinal);
        Assert.DoesNotContain("權衡策略", shardChunks[0].Content, StringComparison.Ordinal);
        Assert.Contains("CHAPTER_TWO_UNIQUE_MARKER", shardChunks[0].Content, StringComparison.Ordinal);

        // Verify sequential Index and accurate EstimatedTokens
        for (int i = 0; i < chunks.Count; i++)
        {
            Assert.Equal(i, chunks[i].Index);
            Assert.Equal(counter.CountTokens(chunks[i].Content), chunks[i].EstimatedTokens);
        }
    }

    [Fact]
    public void Chunk_ReportsTheSourceSectionIndexEvenWhenHeadingsRepeat()
    {
        var doc = new ParsedDocument
        {
            FileName = "handbook.md",
            FileExtension = ".md",
            DocumentKind = DocumentKind.Text,
            Sections =
            [
                new DocumentSection { HeadingPath = ["Notes"], Blocks = [new ParagraphBlock("First notes body.")] },
                new DocumentSection { HeadingPath = ["Empty"], Blocks = [] },
                new DocumentSection { HeadingPath = ["Notes"], Blocks = [new ParagraphBlock(string.Join(" ", Enumerable.Repeat("Second notes body sentence.", 60)))] },
            ],
        };

        var chunks = new StructureAwareChunker().Chunk(doc, new ChunkOptions { MaxTokens = 60, OverlapTokens = 0 });

        Assert.Equal(0, chunks[0].Source.SectionIndex);
        Assert.True(chunks.Count > 2);
        Assert.All(chunks.Skip(1), static c => Assert.Equal(2, c.Source.SectionIndex));
    }

    [Fact]
    public void Chunk_DifferentDocumentSections_NeverBleedsOverlapAcrossSections()
    {
        var doc = new ParsedDocument
        {
            FileName = "paper.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 1,
                    HeadingPath = ["Introduction"],
                    Blocks =
                    [
                        new ParagraphBlock("Alpha sentence one on page one. Alpha sentence two on page one. TAIL_FROM_PAGE_ONE."),
                    ],
                },
                new DocumentSection
                {
                    PageNumber = 2,
                    HeadingPath = ["Introduction"],
                    Blocks =
                    [
                        new ParagraphBlock("Beta sentence one on page two."),
                    ],
                },
            ],
        };

        var chunker = new StructureAwareChunker();
        var chunks = chunker.Chunk(doc, new ChunkOptions { MaxTokens = 120, OverlapTokens = 64 });

        Assert.Equal(2, chunks.Count);
        Assert.Equal(1, chunks[0].Source.PageNumber);
        Assert.Equal(2, chunks[1].Source.PageNumber);
        Assert.DoesNotContain("TAIL_FROM_PAGE_ONE", chunks[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_SectionAndImageVisionDescriptions_AreFusedIntoChunks()
    {
        var doc = new ParsedDocument
        {
            FileName = "scanned.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 3,
                    NeedsVisionFallback = true,
                    VisionDescription = "這是掃描頁面的 VLM 辨識全文內容。",
                    Blocks =
                    [
                        new ImageBlock
                        {
                            Caption = "系統架構圖",
                            VisionDescription = "架構圖包含 API Gateway 與三台微服務節點。",
                        },
                    ],
                },
            ],
        };

        var chunker = new StructureAwareChunker();
        var chunks = chunker.Chunk(doc);

        Assert.Single(chunks);
        Assert.Equal(3, chunks[0].Source.PageNumber);
        Assert.Contains("系統架構圖", chunks[0].Content, StringComparison.Ordinal);
        Assert.Contains("架構圖包含 API Gateway 與三台微服務節點。", chunks[0].Content, StringComparison.Ordinal);
        Assert.Contains("這是掃描頁面的 VLM 辨識全文內容。", chunks[0].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_IncludeContextHeaderFalse_OmitsPrefixFromContent()
    {
        var doc = new ParsedDocument
        {
            FileName = "notes.md",
            FileExtension = ".md",
            DocumentKind = DocumentKind.Text,
            Sections =
            [
                new DocumentSection
                {
                    HeadingPath = ["Section A"],
                    Blocks = [new ParagraphBlock("Plain body text.")],
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var chunks = chunker.Chunk(doc, new ChunkOptions { IncludeContextHeader = false });

        Assert.Single(chunks);
        Assert.Null(chunks[0].ContextHeader);
        Assert.Equal("Plain body text.", chunks[0].Content);
        Assert.Equal(counter.CountTokens("Plain body text."), chunks[0].EstimatedTokens);
    }

    [Fact]
    public void Chunk_EmptyDocument_ReturnsEmptyList()
    {
        var doc = new ParsedDocument
        {
            FileName = "empty.docx",
            FileExtension = ".docx",
            DocumentKind = DocumentKind.Word,
            Sections = [],
        };

        var chunker = new StructureAwareChunker();
        var chunks = chunker.Chunk(doc);

        Assert.Empty(chunks);
    }

    [Fact]
    public void Chunk_LongCodeBlock_SplitsAlongLineBoundariesWithFences()
    {
        string code = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"Console.WriteLine(\"Line {i:D2}\");"));
        var doc = new ParsedDocument
        {
            FileName = "Program.cs",
            FileExtension = ".cs",
            DocumentKind = DocumentKind.Text,
            Sections =
            [
                new DocumentSection
                {
                    Blocks = [new CodeBlock(code, "csharp")],
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var chunks = chunker.Chunk(doc, new ChunkOptions { MaxTokens = 90 });

        Assert.True(chunks.Count >= 2);
        Assert.All(chunks, chunk =>
        {
            Assert.Contains("```csharp", chunk.Content, StringComparison.Ordinal);
            Assert.EndsWith("```", chunk.Content, StringComparison.Ordinal);
            Assert.Equal(counter.CountTokens(chunk.Content), chunk.EstimatedTokens);
        });
    }
}
