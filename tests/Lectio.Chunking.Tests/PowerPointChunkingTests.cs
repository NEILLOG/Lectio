using Lectio.Abstractions;
using Lectio.Chunking;
using Xunit;

namespace Lectio.Chunking.Tests;

public sealed class PowerPointChunkingTests
{
    [Fact]
    public void Chunk_SlideWithinExpandedBudget_EmitsSingleUnifiedChunk()
    {
        var doc = new ParsedDocument
        {
            FileName = "季度報告.pptx",
            FileExtension = ".pptx",
            DocumentKind = DocumentKind.PowerPoint,
            Sections =
            [
                new DocumentSection
                {
                    Title = "Q4 營運成果",
                    SlideNumber = 1,
                    Blocks =
                    [
                        new ParagraphBlock("本季營收年增 24%，主要受惠於企業級授權方案成長。"),
                        new TableBlock
                        {
                            Headers = ["區域", "成長率"],
                            Rows = [["亞太", "+30%"], ["北美", "+18%"]],
                        },
                        new ImageBlock
                        {
                            Caption = "區域佔比圓餅圖",
                            VisionDescription = "亞太區佔整體營收 55%。",
                        },
                    ],
                    VisionDescription = "投影片右側顯示產品升級路線圖。",
                    SpeakerNotes = "講者補充：明年第一季將推出多租戶快取功能。",
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var chunks = chunker.Chunk(doc, new ChunkOptions { MaxTokens = 250, SlideAsSingleChunk = true });

        Assert.Single(chunks);
        var chunk = chunks[0];
        Assert.Equal(0, chunk.Index);
        Assert.Equal(1, chunk.Source.SlideNumber);
        Assert.Equal("[季度報告.pptx > Slide 1 > Q4 營運成果]", chunk.ContextHeader);
        Assert.Equal(counter.CountTokens(chunk.Content), chunk.EstimatedTokens);

        Assert.Contains("Q4 營運成果", chunk.Content, StringComparison.Ordinal);
        Assert.Contains("本季營收年增 24%", chunk.Content, StringComparison.Ordinal);
        Assert.Contains("| 區域 | 成長率 |", chunk.Content, StringComparison.Ordinal);
        Assert.Contains("亞太區佔整體營收 55%", chunk.Content, StringComparison.Ordinal);
        Assert.Contains("投影片右側顯示產品升級路線圖", chunk.Content, StringComparison.Ordinal);
        Assert.Contains("明年第一季將推出多租戶快取功能", chunk.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_SlideExceedingMultiplierBudget_SplitsAndPreservesSlideTitleAndNumber()
    {
        var longParagraphs = Enumerable.Range(1, 8)
            .Select(i => (DocumentBlock)new ParagraphBlock(
                $"第 {i} 點重點說明：本季度架構重構顯著降低端到端延遲並提升文件解析吞吐量，確保高併發場景穩定運行。"))
            .ToArray();

        var doc = new ParsedDocument
        {
            FileName = "架構演進.pptx",
            FileExtension = ".pptx",
            DocumentKind = DocumentKind.PowerPoint,
            Sections =
            [
                new DocumentSection
                {
                    Title = "效能優化總結",
                    SlideNumber = 5,
                    Blocks = longParagraphs,
                    VisionDescription = "吞吐量圖表顯示 P99 延遲由 800ms 降至 180ms。",
                    SpeakerNotes = "備忘稿提醒強調零拷貝串流處理的收益。",
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var options = new ChunkOptions
        {
            MaxTokens = 140,
            SlideAsSingleChunk = true,
            SlideMaxTokenMultiplier = 1.5,
        };

        var chunks = chunker.Chunk(doc, options);

        Assert.True(chunks.Count >= 2, $"Expected oversized slide to split into >= 2 chunks, got {chunks.Count}");

        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            Assert.Equal(i, chunk.Index);
            Assert.Equal(5, chunk.Source.SlideNumber);
            Assert.Equal("[架構演進.pptx > Slide 5 > 效能優化總結]", chunk.ContextHeader);
            Assert.StartsWith("[架構演進.pptx > Slide 5 > 效能優化總結]\n", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("# 效能優化總結", chunk.Content, StringComparison.Ordinal);
            Assert.Equal(counter.CountTokens(chunk.Content), chunk.EstimatedTokens);
        }

        string combined = string.Join('\n', chunks.Select(c => c.Content));
        Assert.Contains("P99 延遲由 800ms 降至 180ms", combined, StringComparison.Ordinal);
        Assert.Contains("零拷貝串流處理的收益", combined, StringComparison.Ordinal);
    }
}
