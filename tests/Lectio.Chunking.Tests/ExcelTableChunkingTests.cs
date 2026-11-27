using Lectio.Abstractions;
using Lectio.Chunking;
using Xunit;

namespace Lectio.Chunking.Tests;

public sealed class ExcelTableChunkingTests
{
    [Fact]
    public void Chunk_100RowExcelTable_SplitsWithHeadersAndContiguousRowRanges()
    {
        var rows = Enumerable.Range(1, 100)
            .Select(i => (IReadOnlyList<string>)[$"ID-{i:D3}", $"產品項目_{i}", $"${i * 100}", $"備註說明第{i}筆資料"])
            .ToArray();

        var doc = new ParsedDocument
        {
            FileName = "報告.xlsx",
            FileExtension = ".xlsx",
            DocumentKind = DocumentKind.Excel,
            Sections =
            [
                new DocumentSection
                {
                    Title = "營收表",
                    SheetName = "營收表",
                    Blocks =
                    [
                        new TableBlock
                        {
                            SheetName = "營收表",
                            Headers = ["編號", "品項", "金額", "說明"],
                            Rows = rows,
                            StartRowIndex = 2,
                        },
                    ],
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var options = new ChunkOptions { MaxTokens = 180 };

        var chunks = chunker.Chunk(doc, options);

        Assert.True(chunks.Count > 3, $"Expected table to split into > 3 chunks, got {chunks.Count}");

        var recoveredRowIds = new List<string>();
        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            Assert.Equal(i, chunk.Index);
            Assert.Equal(counter.CountTokens(chunk.Content), chunk.EstimatedTokens);
            Assert.Equal("[報告.xlsx > 營收表]", chunk.ContextHeader);
            Assert.StartsWith("[報告.xlsx > 營收表]\n", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("| 編號 | 品項 | 金額 | 說明 |", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("| --- | --- | --- | --- |", chunk.Content, StringComparison.Ordinal);
            Assert.Equal("營收表", chunk.Source.SheetName);
            Assert.Equal(DocumentKind.Excel, chunk.Source.DocumentKind);
            Assert.NotNull(chunk.Source.RowStart);
            Assert.NotNull(chunk.Source.RowEnd);
            Assert.True(chunk.Source.RowStart <= chunk.Source.RowEnd);

            if (i == 0)
            {
                Assert.Equal(2, chunk.Source.RowStart);
            }
            else
            {
                Assert.Equal(chunks[i - 1].Source.RowEnd!.Value + 1, chunk.Source.RowStart);
            }

            foreach (string line in chunk.Content.Split('\n'))
            {
                if (line.StartsWith("| ID-", StringComparison.Ordinal))
                {
                    string id = line.Split('|', StringSplitOptions.TrimEntries)[1];
                    recoveredRowIds.Add(id);
                }
            }
        }

        Assert.Equal(101, chunks[^1].Source.RowEnd);
        Assert.Equal(100, recoveredRowIds.Count);
        for (int i = 1; i <= 100; i++)
        {
            Assert.Equal($"ID-{i:D3}", recoveredRowIds[i - 1]);
        }
    }

    [Fact]
    public void Chunk_MergedCellHtmlTable_PreservesTableTheadTbodyAndRowspanGroups()
    {
        var bodyTrs = new List<string>();
        for (int g = 1; g <= 12; g++)
        {
            bodyTrs.Add(
                $"<tr><td rowspan=\"2\">群組{g}</td><td colspan=\"2\">明細{g}-A</td><td>{g * 10}</td></tr>");
            bodyTrs.Add(
                $"<tr><td colspan=\"2\">明細{g}-B</td><td>{g * 20}</td></tr>");
        }

        string html =
            $"""
            <table class="report">
            <thead>
            <tr><th>分類</th><th>項目</th><th>子項</th><th>數值</th></tr>
            </thead>
            <tbody>
            {string.Join('\n', bodyTrs)}
            </tbody>
            </table>
            """;

        var doc = new ParsedDocument
        {
            FileName = "合併報表.xlsx",
            FileExtension = ".xlsx",
            DocumentKind = DocumentKind.Excel,
            Sections =
            [
                new DocumentSection
                {
                    SheetName = "彙總",
                    Blocks =
                    [
                        new TableBlock
                        {
                            SheetName = "彙總",
                            HasMergedCells = true,
                            Headers = ["分類", "項目", "子項", "數值"],
                            HtmlRepresentation = html,
                            StartRowIndex = 1,
                        },
                    ],
                },
            ],
        };

        var counter = new HeuristicTokenCounter();
        var chunker = new StructureAwareChunker(counter);
        var options = new ChunkOptions { MaxTokens = 250 };

        var chunks = chunker.Chunk(doc, options);

        Assert.True(chunks.Count > 1, "Expected large HTML table to split into multiple chunks.");

        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            Assert.Equal(i, chunk.Index);
            Assert.Equal(counter.CountTokens(chunk.Content), chunk.EstimatedTokens);
            Assert.Contains("<table class=\"report\">", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("<thead>", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("</thead>", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("<tbody>", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("</tbody>", chunk.Content, StringComparison.Ordinal);
            Assert.Contains("</table>", chunk.Content, StringComparison.Ordinal);
            Assert.Equal("彙總", chunk.Source.SheetName);

            // Rowspan=2 groups should stay paired (even row count per chunk)
            int bodySectionStart = chunk.Content.IndexOf("<tbody>", StringComparison.Ordinal);
            string tbodyOnly = chunk.Content[bodySectionStart..];
            int trCount = tbodyOnly.Split("<tr>", StringSplitOptions.None).Length - 1;
            Assert.True(trCount >= 2 && trCount % 2 == 0, $"Rowspan=2 group was split unexpectedly in chunk {i}: {tbodyOnly}");

            if (i > 0)
            {
                Assert.Equal(chunks[i - 1].Source.RowEnd!.Value + 1, chunk.Source.RowStart);
            }
        }

        Assert.Equal(1, chunks[0].Source.RowStart);
        Assert.Equal(24, chunks[^1].Source.RowEnd);
    }

    [Fact]
    public void Chunk_ExcelSheetWithChartImageBlock_EmitsChartVisionChunk()
    {
        var doc = new ParsedDocument
        {
            FileName = "業績.xlsx",
            FileExtension = ".xlsx",
            DocumentKind = DocumentKind.Excel,
            Sections =
            [
                new DocumentSection
                {
                    SheetName = "圖表頁",
                    Blocks =
                    [
                        new TableBlock
                        {
                            SheetName = "圖表頁",
                            Headers = ["季度", "營收"],
                            Rows = [["Q1", "100"], ["Q2", "150"]],
                        },
                        new ImageBlock
                        {
                            Caption = "年度趨勢圖",
                            VisionDescription = "折線圖顯示 Q1 至 Q2 營收成長 50%。",
                        },
                    ],
                },
            ],
        };

        var chunker = new StructureAwareChunker();
        var chunks = chunker.Chunk(doc);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(0, chunks[0].Index);
        Assert.Equal(1, chunks[1].Index);
        Assert.Equal("圖表頁", chunks[1].Source.SheetName);
        Assert.Contains("年度趨勢圖", chunks[1].Content, StringComparison.Ordinal);
        Assert.Contains("折線圖顯示 Q1 至 Q2 營收成長 50%。", chunks[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_CsvAsTextDocument_SplitsWithHeaderInjectionAndRowRanges()
    {
        var rows = Enumerable.Range(1, 30)
            .Select(i => (IReadOnlyList<string>)[$"U{i:D2}", $"user{i}@example.com", "Active"])
            .ToArray();

        var doc = new ParsedDocument
        {
            FileName = "users.csv",
            FileExtension = ".csv",
            DocumentKind = DocumentKind.Text,
            Sections =
            [
                new DocumentSection
                {
                    Blocks =
                    [
                        new TableBlock
                        {
                            Headers = ["UserId", "Email", "Status"],
                            Rows = rows,
                        },
                    ],
                },
            ],
        };

        var chunker = new StructureAwareChunker();
        var chunks = chunker.Chunk(doc, new ChunkOptions { MaxTokens = 140, InjectTableHeaders = true });

        Assert.True(chunks.Count >= 2);
        Assert.All(chunks, c =>
        {
            Assert.Contains("| UserId | Email | Status |", c.Content, StringComparison.Ordinal);
            Assert.NotNull(c.Source.RowStart);
            Assert.NotNull(c.Source.RowEnd);
        });
        Assert.Equal(1, chunks[0].Source.RowStart);
        Assert.Equal(30, chunks[^1].Source.RowEnd);
    }
}
