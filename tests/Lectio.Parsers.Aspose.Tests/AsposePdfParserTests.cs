using Aspose.Pdf;
using Aspose.Pdf.Text;
using Lectio.Abstractions;
using Xunit;
using PdfPage = Aspose.Pdf.Page;
using PdfRectangle = Aspose.Pdf.Rectangle;

namespace Lectio.Parsers.Aspose.Tests;

[Collection("AsposeGlobalState")]
public sealed class AsposePdfParserTests
{
    [Fact]
    public async Task ParseAsync_MultiPagePdfWithTextAndScannedImagePage_DetectsTextDensityAndRendersPng()
    {
        byte[] samplePng = PngTestHelper.CreateSamplePng(200, 120, "Scanned");
        byte[] pdfBytes = CreateTwoPagePdf(samplePng);

        var parser = new AsposePdfParser();
        using var stream = new MemoryStream(pdfBytes);
        var request = new ParseRequest("quarterly-report.pdf")
        {
            Metadata = new Dictionary<string, string> { ["department"] = "finance" },
        };

        ParsedDocument doc = await parser.ParseAsync(stream, request);

        Assert.Equal(DocumentKind.Pdf, doc.DocumentKind);
        Assert.Equal(".pdf", doc.FileExtension);
        Assert.Equal(nameof(AsposePdfParser), doc.ParserName);
        Assert.Equal("finance", doc.Metadata["department"]);
        Assert.Equal("2", doc.Metadata["pageCount"]);
        Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, doc.Sections.Count);

        // Page 1: High-text-density digital page -> NeedsVisionFallback == false
        DocumentSection page1 = doc.Sections[0];
        Assert.Equal(1, page1.PageNumber);
        Assert.False(page1.NeedsVisionFallback);
        Assert.NotNull(page1.TextDensity);
        Assert.True(page1.TextDensity > 0.0001);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, page1.VisionTaskType);
        Assert.Equal("image/png", page1.PageImageMimeType);
        Assert.Contains(page1.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("Lectio enterprise PDF parser", StringComparison.Ordinal));
        Assert.All(page1.Blocks.OfType<ParagraphBlock>(), p =>
            Assert.DoesNotContain("Evaluation Only. Created with Aspose.PDF", p.Text, StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(page1.PageImageProvider);
        ReadOnlyMemory<byte> page1Png = await page1.PageImageProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(page1Png);

        // Page 2: Image-only page (no selectable text) -> NeedsVisionFallback == true
        DocumentSection page2 = doc.Sections[1];
        Assert.Equal(2, page2.PageNumber);
        Assert.True(page2.NeedsVisionFallback);
        Assert.NotNull(page2.TextDensity);
        Assert.True(page2.TextDensity < 0.0001);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, page2.VisionTaskType);
        Assert.Equal("image/png", page2.PageImageMimeType);

        Assert.NotNull(page2.PageImageProvider);
        ReadOnlyMemory<byte> page2Png = await page2.PageImageProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(page2Png);
    }

    [Fact]
    public async Task ParseAsync_CustomPdfRenderDpi_ProducesHigherResolutionOutput()
    {
        byte[] pdfBytes = CreateTwoPagePdf(PngTestHelper.CreateSamplePng());

        var lowDpiParser = new AsposePdfParser(new AsposeParserOptions { PdfRenderDpi = 72 });
        var highDpiParser = new AsposePdfParser(new AsposeParserOptions { PdfRenderDpi = 200 });

        using var msLow = new MemoryStream(pdfBytes);
        using var msHigh = new MemoryStream(pdfBytes);

        ParsedDocument docLow = await lowDpiParser.ParseAsync(msLow, new ParseRequest("report.pdf"));
        ParsedDocument docHigh = await highDpiParser.ParseAsync(msHigh, new ParseRequest("report.pdf"));

        ReadOnlyMemory<byte> lowBytes = await docLow.Sections[0].PageImageProvider!(CancellationToken.None);
        ReadOnlyMemory<byte> highBytes = await docHigh.Sections[0].PageImageProvider!(CancellationToken.None);

        PngTestHelper.AssertValidPng(lowBytes);
        PngTestHelper.AssertValidPng(highBytes);
        Assert.True(highBytes.Length > lowBytes.Length);
    }

    [Fact]
    public async Task ParseAsync_PasswordProtectedPdf_SucceedsWithPasswordAndThrowsOnWrongPassword()
    {
        using var pdfDoc = new Document();
        PdfPage page = pdfDoc.Pages.Add();
        page.Paragraphs.Add(new TextFragment("Confidential financial forecast for executive board review only. Please verify password access."));
        pdfDoc.Encrypt("pdf-user-pass", "pdf-owner-pass", Permissions.PrintDocument | Permissions.ExtractContent, CryptoAlgorithm.AESx128);

        using var encryptedStream = new MemoryStream();
        pdfDoc.Save(encryptedStream);

        var parser = new AsposePdfParser();

        encryptedStream.Position = 0;
        ParsedDocument doc = await parser.ParseAsync(
            encryptedStream,
            new ParseRequest("encrypted.pdf") { Password = "pdf-user-pass" });

        Assert.Contains(
            doc.Sections[0].Blocks.OfType<ParagraphBlock>(),
            p => p.Text.Contains("Confidential financial forecast", StringComparison.Ordinal));

        encryptedStream.Position = 0;
        LectioException wrongPassword = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(encryptedStream, new ParseRequest("encrypted.pdf") { Password = "wrong-password" }));
        Assert.Equal(LectioErrorCodes.PasswordProtected, wrongPassword.Code);
        Assert.IsAssignableFrom<Exception>(wrongPassword.InnerException);
    }

    private static byte[] CreateTwoPagePdf(byte[] samplePng)
    {
        using var pdfDoc = new Document();
        pdfDoc.Info.Title = "Quarterly Report";
        pdfDoc.Info.Author = "Lectio QA";

        // Page 1: Rich digital text
        PdfPage page1 = pdfDoc.Pages.Add();
        page1.Paragraphs.Add(new TextFragment(
            "Lectio enterprise PDF parser verification document. " +
            "This first page contains sufficient digital text characters to validate text extraction, " +
            "paragraph normalization, metadata propagation, and text density calculation across standard A4 dimensions."));
        page1.Paragraphs.Add(new TextFragment(
            "Additional paragraph verifying multi-paragraph extraction and clean separation without evaluation banner interference."));

        // Page 2: Image-only page (simulating a scanned PDF page)
        PdfPage page2 = pdfDoc.Pages.Add();
        using var pngStream = new MemoryStream(samplePng);
        page2.AddImage(pngStream, new PdfRectangle(100, 500, 400, 700), new PdfRectangle(0, 0, 200, 120), false);

        using var outMs = new MemoryStream();
        pdfDoc.Save(outMs);
        return outMs.ToArray();
    }
}
