using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Text.Tests;

public sealed class ImageDocumentParserTests
{
    [Theory]
    [InlineData("diagram.png", "image/png")]
    [InlineData("photo.jpg", "image/jpeg")]
    [InlineData("scan.JPEG", "image/jpeg")]
    [InlineData("chart.webp", "image/webp")]
    [InlineData("archive.tiff", "image/tiff")]
    [InlineData("bitmap.bmp", "image/bmp")]
    public async Task ParseAsync_SupportedImageExtensions_MapsMimeTypeAndEnablesVisionOcr(
        string fileName,
        string expectedMimeType)
    {
        byte[] imageBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var parser = new ImageDocumentParser();

        ParsedDocument doc;
        using (var stream = new MemoryStream(imageBytes))
        {
            doc = await parser.ParseAsync(stream, new ParseRequest(fileName)
            {
                Metadata = new Dictionary<string, string> { ["source"] = "scanner" },
            });
        }

        Assert.Equal(DocumentKind.Image, doc.DocumentKind);
        Assert.Equal(nameof(ImageDocumentParser), doc.ParserName);
        Assert.Equal(expectedMimeType, doc.Metadata["mimeType"]);
        Assert.Equal("scanner", doc.Metadata["source"]);
        Assert.Empty(doc.Warnings);

        DocumentSection section = Assert.Single(doc.Sections);
        ImageBlock imageBlock = Assert.IsType<ImageBlock>(Assert.Single(section.Blocks));

        Assert.Equal(expectedMimeType, imageBlock.MimeType);
        Assert.True(imageBlock.RequiresVisionAnalysis);
        Assert.Equal(VisionTaskType.GeneralImageOcr, imageBlock.VisionTaskType);
        Assert.NotNull(imageBlock.ImageBytesProvider);

        // Deferred provider must still work after original input stream has been disposed.
        ReadOnlyMemory<byte> provided = await imageBlock.ImageBytesProvider(CancellationToken.None);
        Assert.Equal(imageBytes, provided.ToArray());
    }

    [Fact]
    public async Task ParseAsync_ImageBytesProviderWithCanceledToken_ReturnsCanceledValueTask()
    {
        var parser = new ImageDocumentParser();
        using var stream = new MemoryStream([1, 2, 3, 4]);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("test.png"));
        ImageBlock imageBlock = Assert.IsType<ImageBlock>(Assert.Single(Assert.Single(doc.Sections).Blocks));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => imageBlock.ImageBytesProvider!(cts.Token).AsTask());
    }

    [Fact]
    public async Task ParseAsync_EmptyImageStream_AddsWarning()
    {
        var parser = new ImageDocumentParser();
        using var stream = new MemoryStream([]);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("empty.png"));

        Assert.Single(doc.Warnings);
        ImageBlock imageBlock = Assert.IsType<ImageBlock>(Assert.Single(Assert.Single(doc.Sections).Blocks));
        Assert.True(imageBlock.RequiresVisionAnalysis);
    }

    [Fact]
    public async Task ParseAsync_ExceedsMaxFileSizeLimit_ThrowsFileTooLarge()
    {
        byte[] payload = new byte[512];
        var parser = new ImageDocumentParser(new TextParserOptions { MaxFileSizeBytes = 1024 });
        using var stream = new MemoryStream(payload);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => parser.ParseAsync(stream, new ParseRequest("huge.png") { MaxFileSizeBytes = 256 }));

        Assert.Equal(LectioErrorCodes.FileTooLarge, ex.Code);
    }

    [Fact]
    public void SupportedExtensions_ContainsExpectedImageExtensions()
    {
        var parser = new ImageDocumentParser();
        string[] expected = [".png", ".jpg", ".jpeg", ".webp", ".tiff", ".bmp"];

        Assert.Equal(expected, parser.SupportedExtensions);
    }
}
