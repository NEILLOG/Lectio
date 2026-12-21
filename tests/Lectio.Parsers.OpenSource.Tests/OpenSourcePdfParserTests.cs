using Lectio.Abstractions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Lectio.Parsers.OpenSource.Tests;

public sealed class OpenSourcePdfParserTests
{
    [Fact]
    public void MetadataProperties_MatchOpenSourceCapabilitiesAndPriority()
    {
        var parser = new OpenSourcePdfParser();

        Assert.Equal([".pdf"], parser.SupportedExtensions);
        Assert.Equal(100, parser.Priority);
        Assert.True(parser.Capabilities.SupportsPageRendering);
        Assert.False(parser.Capabilities.SupportsChartRendering);
        Assert.False(parser.Capabilities.SupportsLegacyFormats);
        Assert.False(parser.Capabilities.SupportsFormulaCalculation);
    }

    [Fact]
    public async Task ParseAsync_TextAndBlankPages_ComputesDensityTriggersVisionFallbackAndRendersPng()
    {
        byte[] pdfBytes = CreateTwoPagePdf();
        using var stream = new MemoryStream(pdfBytes);
        var parser = new OpenSourcePdfParser();

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("report.pdf"));

        Assert.Equal(DocumentKind.Pdf, doc.DocumentKind);
        Assert.Equal(".pdf", doc.FileExtension);
        Assert.Equal(nameof(OpenSourcePdfParser), doc.ParserName);
        Assert.Equal(2, doc.Sections.Count);

        // Page 1: text-rich page -> NeedsVisionFallback = false
        DocumentSection page1 = doc.Sections[0];
        Assert.Equal(1, page1.PageNumber);
        Assert.False(page1.NeedsVisionFallback);
        Assert.NotNull(page1.TextDensity);
        Assert.True(page1.TextDensity > OpenSourcePdfOptions.DefaultMinTextDensity);
        Assert.Equal("image/png", page1.PageImageMimeType);
        Assert.NotNull(page1.PageImageProvider);
        Assert.NotEmpty(page1.Blocks);

        string page1Text = string.Join('\n', page1.Blocks.OfType<ParagraphBlock>().Select(static p => p.Text));
        Assert.Contains("Lectio RAG document parsing pipeline", page1Text, StringComparison.Ordinal);

        // Page 2: simulated scanned/blank page -> NeedsVisionFallback = true
        DocumentSection page2 = doc.Sections[1];
        Assert.Equal(2, page2.PageNumber);
        Assert.True(page2.NeedsVisionFallback);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, page2.VisionTaskType);
        Assert.NotNull(page2.TextDensity);
        Assert.True(page2.TextDensity < OpenSourcePdfOptions.DefaultMinTextDensity);
        Assert.Equal("image/png", page2.PageImageMimeType);
        Assert.NotNull(page2.PageImageProvider);

        // Invoke deferred PageImageProvider on both pages and verify PNG magic header (89 50 4E 47)
        ReadOnlyMemory<byte> page1Png = await page1.PageImageProvider(CancellationToken.None);
        TestPngData.AssertPngHeader(page1Png);

        ReadOnlyMemory<byte> page2Png = await page2.PageImageProvider(CancellationToken.None);
        TestPngData.AssertPngHeader(page2Png);
    }

    [Fact]
    public async Task ParseAsync_CustomThreshold_TriggersVisionFallbackAccordingly()
    {
        byte[] pdfBytes = CreateTwoPagePdf();
        using var stream = new MemoryStream(pdfBytes);
        var parser = new OpenSourcePdfParser(new OpenSourcePdfOptions
        {
            MinVisibleCharactersPerPage = 5000,
            Priority = 150,
        });

        Assert.Equal(150, parser.Priority);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("report.pdf"));

        Assert.All(doc.Sections, section =>
        {
            Assert.True(section.NeedsVisionFallback);
            Assert.Equal(VisionTaskType.PdfPageToMarkdown, section.VisionTaskType);
        });
    }

    [Fact]
    public async Task ParseAsync_ExceedingMaxFileSize_ThrowsFileTooLarge()
    {
        byte[] pdfBytes = CreateTwoPagePdf();
        using var stream = new MemoryStream(pdfBytes);
        var parser = new OpenSourcePdfParser();

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(stream, new ParseRequest("report.pdf") { MaxFileSizeBytes = 10 }));

        Assert.Equal(LectioErrorCodes.FileTooLarge, ex.Code);
    }

    private static byte[] CreateTwoPagePdf()
    {
        var builder = new PdfDocumentBuilder();
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);

        PdfPageBuilder page1 = builder.AddPage(PageSize.Letter);
        page1.AddText(
            "Lectio RAG document parsing pipeline extracts structured sections, tables, and headings reliably.",
            12,
            new PdfPoint(40, 720),
            font);
        page1.AddText(
            "This native text page contains sufficient visible characters so vision fallback is not required.",
            12,
            new PdfPoint(40, 690),
            font);

        PdfPageBuilder page2 = builder.AddPage(PageSize.Letter);
        page2.DrawRectangle(new PdfPoint(60, 500), 200, 120, 1.5);
        page2.AddText("Scan", 10, new PdfPoint(65, 630), font);

        return builder.Build();
    }
}
