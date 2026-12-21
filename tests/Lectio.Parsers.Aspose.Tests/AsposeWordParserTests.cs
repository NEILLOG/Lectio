using Aspose.Words;
using Aspose.Words.Drawing;
using Aspose.Words.Drawing.Charts;
using Aspose.Words.Saving;
using Aspose.Words.Tables;
using Lectio.Abstractions;
using Xunit;
using WordCellMerge = Aspose.Words.Tables.CellMerge;

namespace Lectio.Parsers.Aspose.Tests;

[Collection("AsposeGlobalState")]
public sealed class AsposeWordParserTests
{
    [Fact]
    public async Task ParseAsync_DocxWithHeadingsListsMergedTableAndEmbeddedImage_ExtractsFullStructure()
    {
        byte[] samplePng = PngTestHelper.CreateSamplePng(140, 90, "WordImg");
        byte[] docxBytes = CreateComplexWordDocument(samplePng, SaveFormat.Docx);

        var parser = new AsposeWordParser();
        using var stream = new MemoryStream(docxBytes);
        var request = new ParseRequest("architecture-spec.docx")
        {
            Metadata = new Dictionary<string, string> { ["source"] = "unit-test" },
        };

        ParsedDocument doc = await parser.ParseAsync(stream, request);

        Assert.Equal(DocumentKind.Word, doc.DocumentKind);
        Assert.Equal(".docx", doc.FileExtension);
        Assert.Equal(nameof(AsposeWordParser), doc.ParserName);
        Assert.Equal("unit-test", doc.Metadata["source"]);
        Assert.NotEmpty(doc.Warnings);
        Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));

        // Verify evaluation watermark paragraphs were safely filtered while keeping real headings & body text.
        Assert.All(doc.Sections, section =>
        {
            foreach (DocumentBlock block in section.Blocks)
            {
                if (block is ParagraphBlock p)
                {
                    Assert.DoesNotContain("Evaluation Only. Created with Aspose.Words", p.Text, StringComparison.OrdinalIgnoreCase);
                }
            }
        });

        DocumentSection? chapter1 = doc.Sections.FirstOrDefault(s => s.Title == "系統總覽");
        Assert.NotNull(chapter1);
        Assert.Equal(["系統總覽"], chapter1.HeadingPath);
        Assert.Contains(chapter1.Blocks.OfType<HeadingBlock>(), h => h.Level == 1 && h.Text == "系統總覽");
        Assert.Contains(chapter1.Blocks.OfType<ParagraphBlock>(), p => !p.IsListItem && p.Text.Contains("企業級文件解析引擎", StringComparison.Ordinal));
        Assert.Contains(chapter1.Blocks.OfType<ParagraphBlock>(), p => p.IsListItem && p.Text.Contains("支援 Word 檔案", StringComparison.Ordinal));
        Assert.Contains(chapter1.Blocks.OfType<ParagraphBlock>(), p => p.IsListItem && p.Text.Contains("第一步驟", StringComparison.Ordinal));

        DocumentSection? subSection = doc.Sections.FirstOrDefault(s => s.Title == "表格與圖表設計");
        Assert.NotNull(subSection);
        Assert.Equal(["系統總覽", "表格與圖表設計"], subSection.HeadingPath);

        List<TableBlock> tables = subSection.Blocks.OfType<TableBlock>().ToList();
        Assert.Equal(2, tables.Count);

        // Simple non-merged table -> MarkdownRepresentation
        TableBlock simpleTable = tables[0];
        Assert.False(simpleTable.HasMergedCells);
        Assert.Null(simpleTable.HtmlRepresentation);
        Assert.NotNull(simpleTable.MarkdownRepresentation);
        Assert.Equal(["元件", "狀態"], simpleTable.Headers);
        Assert.Contains(["AsposeWordParser", "啟用"], simpleTable.Rows);

        // Merged table -> HtmlRepresentation with colspan & rowspan & thead
        TableBlock mergedTable = tables[1];
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("合併表頭", mergedTable.HtmlRepresentation, StringComparison.Ordinal);

        // Embedded image & chart -> deferred ImageBytesProvider returning valid PNG bytes
        List<ImageBlock> images = subSection.Blocks.OfType<ImageBlock>().ToList();
        Assert.Equal(2, images.Count);

        ImageBlock embeddedImage = images[0];
        Assert.Equal("image/png", embeddedImage.MimeType);
        Assert.Contains("系統圖", embeddedImage.AltText);
        Assert.Contains("架構示意圖", embeddedImage.AltText);
        Assert.True(embeddedImage.RequiresVisionAnalysis);
        Assert.Equal(VisionTaskType.GeneralImageOcr, embeddedImage.VisionTaskType);
        Assert.NotNull(embeddedImage.ImageBytesProvider);
        ReadOnlyMemory<byte> extractedPng = await embeddedImage.ImageBytesProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(extractedPng);

        ImageBlock chartImage = images[1];
        Assert.Equal("image/png", chartImage.MimeType);
        Assert.Equal(VisionTaskType.ChartSummary, chartImage.VisionTaskType);
        Assert.True(chartImage.RequiresVisionAnalysis);
        Assert.NotNull(chartImage.ImageBytesProvider);
        ReadOnlyMemory<byte> renderedChartPng = await chartImage.ImageBytesProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(renderedChartPng);
    }

    [Theory]
    [InlineData(".doc", SaveFormat.Doc)]
    [InlineData(".rtf", SaveFormat.Rtf)]
    public async Task ParseAsync_LegacyDocAndRtfFormats_ExtractsTextAndHeadings(string extension, SaveFormat saveFormat)
    {
        var document = new Document();
        var builder = new DocumentBuilder(document);
        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Heading1;
        builder.Writeln("傳統格式標題");
        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Normal;
        builder.Writeln("這是一份傳統格式文件的段落內容。");

        using var saved = new MemoryStream();
        document.Save(saved, saveFormat);
        saved.Position = 0;

        var parser = new AsposeWordParser();
        ParsedDocument parsed = await parser.ParseAsync(saved, new ParseRequest($"legacy{extension}"));

        Assert.Equal(DocumentKind.Word, parsed.DocumentKind);
        Assert.Equal(extension, parsed.FileExtension);
        DocumentSection section = Assert.Single(parsed.Sections, s => s.Title == "傳統格式標題");
        Assert.Contains(section.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("傳統格式文件", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseAsync_PasswordProtectedDocx_SucceedsWithPasswordAndThrowsOnWrongPassword()
    {
        var document = new Document();
        var builder = new DocumentBuilder(document);
        builder.Writeln("機密合約條款：僅授權人員可閱讀。");

        using var encryptedStream = new MemoryStream();
        document.Save(encryptedStream, new OoxmlSaveOptions(SaveFormat.Docx)
        {
            Password = "word-secret-password",
        });

        var parser = new AsposeWordParser();

        encryptedStream.Position = 0;
        ParsedDocument doc = await parser.ParseAsync(
            encryptedStream,
            new ParseRequest("secret.docx") { Password = "word-secret-password" });

        Assert.Contains(
            doc.Sections.SelectMany(static s => s.Blocks).OfType<ParagraphBlock>(),
            p => p.Text.Contains("機密合約條款", StringComparison.Ordinal));

        encryptedStream.Position = 0;
        LectioException wrongPassword = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(encryptedStream, new ParseRequest("secret.docx") { Password = "wrong-password" }));
        Assert.Equal(LectioErrorCodes.PasswordProtected, wrongPassword.Code);
        Assert.IsAssignableFrom<Exception>(wrongPassword.InnerException);
    }

    private static byte[] CreateComplexWordDocument(byte[] samplePng, SaveFormat format)
    {
        var doc = new Document();
        doc.BuiltInDocumentProperties.Title = "Lectio Architecture";
        doc.BuiltInDocumentProperties.Author = "Lectio Test";

        var builder = new DocumentBuilder(doc);

        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Heading1;
        builder.Writeln("系統總覽");

        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Normal;
        builder.Writeln("Lectio 是一套企業級文件解析引擎，支援繁體中文與跨平台渲染。");

        builder.ListFormat.ApplyBulletDefault();
        builder.Writeln("支援 Word 檔案");
        builder.ListFormat.RemoveNumbers();

        builder.ListFormat.ApplyNumberDefault();
        builder.Writeln("第一步驟：讀取串流");
        builder.ListFormat.RemoveNumbers();

        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Heading2;
        builder.Writeln("表格與圖表設計");

        builder.ParagraphFormat.StyleIdentifier = StyleIdentifier.Normal;

        // Simple non-merged table
        builder.StartTable();
        builder.InsertCell();
        builder.Write("元件");
        builder.InsertCell();
        builder.Write("狀態");
        builder.EndRow();
        builder.InsertCell();
        builder.Write("AsposeWordParser");
        builder.InsertCell();
        builder.Write("啟用");
        builder.EndRow();
        builder.EndTable();

        builder.Writeln();

        // Merged table (horizontal + vertical merge)
        builder.StartTable();
        builder.RowFormat.HeadingFormat = true;
        builder.InsertCell();
        builder.CellFormat.HorizontalMerge = WordCellMerge.First;
        builder.Write("合併表頭");
        builder.InsertCell();
        builder.CellFormat.HorizontalMerge = WordCellMerge.Previous;
        builder.EndRow();

        builder.RowFormat.HeadingFormat = false;
        builder.InsertCell();
        builder.CellFormat.HorizontalMerge = WordCellMerge.None;
        builder.CellFormat.VerticalMerge = WordCellMerge.First;
        builder.Write("跨列分類");
        builder.InsertCell();
        builder.CellFormat.VerticalMerge = WordCellMerge.None;
        builder.Write("項目 A");
        builder.EndRow();

        builder.InsertCell();
        builder.CellFormat.VerticalMerge = WordCellMerge.Previous;
        builder.InsertCell();
        builder.CellFormat.VerticalMerge = WordCellMerge.None;
        builder.Write("項目 B");
        builder.EndRow();
        builder.EndTable();

        // Embedded raster image
        var imgShape = new Shape(doc, ShapeType.Image)
        {
            Width = 120,
            Height = 80,
            AlternativeText = "架構示意圖",
            Title = "系統圖",
        };
        imgShape.ImageData.ImageBytes = samplePng;
        builder.InsertNode(imgShape);
        builder.Writeln();

        // Embedded chart
        Shape chartShape = builder.InsertChart(ChartType.Column, 320, 200);
        chartShape.Chart.Title.Text = "季度成長圖";

        using var outMs = new MemoryStream();
        doc.Save(outMs, format);
        return outMs.ToArray();
    }
}
