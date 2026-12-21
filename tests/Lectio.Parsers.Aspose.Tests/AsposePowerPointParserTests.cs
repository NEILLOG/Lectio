using Aspose.Slides;
using Aspose.Slides.Charts;
using Aspose.Slides.Export;
using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Aspose.Tests;

[Collection("AsposeGlobalState")]
public sealed class AsposePowerPointParserTests
{
    [Fact]
    public async Task ParseAsync_PptxWithTitlesBulletsMergedTableSpeakerNotesAndVisualShapes_ExtractsAndRendersPng()
    {
        byte[] samplePng = PngTestHelper.CreateSamplePng(160, 100, "Diagram");
        byte[] pptxBytes = CreateComplexPresentation(samplePng, SaveFormat.Pptx);

        var parser = new AsposePowerPointParser();
        using var stream = new MemoryStream(pptxBytes);
        var request = new ParseRequest("architecture-deck.pptx")
        {
            Metadata = new Dictionary<string, string> { ["deck"] = "v1" },
        };

        ParsedDocument doc = await parser.ParseAsync(stream, request);

        Assert.Equal(DocumentKind.PowerPoint, doc.DocumentKind);
        Assert.Equal(".pptx", doc.FileExtension);
        Assert.Equal(nameof(AsposePowerPointParser), doc.ParserName);
        Assert.Equal("v1", doc.Metadata["deck"]);
        Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, doc.Sections.Count);

        // Slide 1: Text & Speaker notes (Aspose.Slides Evaluation Mode truncates long strings cleanly while preserving structure)
        DocumentSection slide1 = doc.Sections[0];
        Assert.Equal(1, slide1.SlideNumber);
        Assert.NotNull(slide1.Title);
        Assert.StartsWith("平台架構", slide1.Title, StringComparison.Ordinal);
        Assert.Equal([slide1.Title], slide1.HeadingPath);
        Assert.NotNull(slide1.SpeakerNotes);
        Assert.StartsWith("講者補充", slide1.SpeakerNotes, StringComparison.Ordinal);
        Assert.False(slide1.NeedsVisionFallback);
        Assert.Equal(VisionTaskType.SlideDiagramDescribe, slide1.VisionTaskType);
        Assert.Equal("image/png", slide1.PageImageMimeType);
        Assert.Contains(slide1.Blocks.OfType<ParagraphBlock>(), p => p.IsListItem && p.Text.StartsWith("支援", StringComparison.Ordinal));
        Assert.DoesNotContain(slide1.Blocks.OfType<ParagraphBlock>(), p => p.Text.StartsWith("Copyr", StringComparison.Ordinal));

        Assert.NotNull(slide1.PageImageProvider);
        ReadOnlyMemory<byte> slide1Png = await slide1.PageImageProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(slide1Png);

        // Slide 2: Merged Table + Picture/Shape/Chart -> NeedsVisionFallback = true + valid PNG rendering
        DocumentSection slide2 = doc.Sections[1];
        Assert.Equal(2, slide2.SlideNumber);
        Assert.NotNull(slide2.Title);
        Assert.StartsWith("服務矩陣", slide2.Title, StringComparison.Ordinal);
        Assert.True(slide2.NeedsVisionFallback);
        Assert.Equal(VisionTaskType.SlideDiagramDescribe, slide2.VisionTaskType);
        Assert.Equal("image/png", slide2.PageImageMimeType);

        TableBlock mergedTable = Assert.Single(slide2.Blocks.OfType<TableBlock>());
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("合併", mergedTable.HtmlRepresentation, StringComparison.Ordinal);

        Assert.NotNull(slide2.PageImageProvider);
        ReadOnlyMemory<byte> slide2Png = await slide2.PageImageProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(slide2Png);
    }

    [Fact]
    public async Task ParseAsync_LegacyPptAndPasswordProtectedPptx_WorksCleanly()
    {
        using var pres = new Presentation();
        ISlide slide = pres.Slides[0];
        IAutoShape textShape = slide.Shapes.AddAutoShape(ShapeType.Rectangle, 40, 40, 500, 100);
        textShape.AddTextFrame("Legacy PPT 內容測試");

        using var pptStream = new MemoryStream();
        pres.Save(pptStream, SaveFormat.Ppt);
        pptStream.Position = 0;

        var parser = new AsposePowerPointParser();
        ParsedDocument pptDoc = await parser.ParseAsync(pptStream, new ParseRequest("legacy.ppt"));
        Assert.Equal(".ppt", pptDoc.FileExtension);
        Assert.Equal(DocumentKind.PowerPoint, pptDoc.DocumentKind);
        DocumentSection pptSlide = Assert.Single(pptDoc.Sections);
        Assert.Contains(pptSlide.Blocks.OfType<ParagraphBlock>(), p => p.Text.StartsWith("Legac", StringComparison.Ordinal));
        PngTestHelper.AssertValidPng(await pptSlide.PageImageProvider!(CancellationToken.None));

        // Encrypted PPTX
        pres.ProtectionManager.Encrypt("slide-secret");
        using var encryptedStream = new MemoryStream();
        pres.Save(encryptedStream, SaveFormat.Pptx);

        encryptedStream.Position = 0;
        ParsedDocument unlocked = await parser.ParseAsync(encryptedStream, new ParseRequest("secret.pptx") { Password = "slide-secret" });
        Assert.Single(unlocked.Sections);

        encryptedStream.Position = 0;
        LectioException wrongPassword = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(encryptedStream, new ParseRequest("secret.pptx") { Password = "wrong" }));
        Assert.Equal(LectioErrorCodes.PasswordProtected, wrongPassword.Code);
        Assert.IsAssignableFrom<Exception>(wrongPassword.InnerException);
    }

    private static byte[] CreateComplexPresentation(byte[] samplePng, SaveFormat format)
    {
        using var pres = new Presentation();
        pres.DocumentProperties.Title = "Architecture Deck";
        pres.DocumentProperties.Author = "Platform Team";

        // Slide 1: Title + bulleted body textbox + Speaker Notes
        ILayoutSlide titleOnlyLayout = pres.LayoutSlides.GetByType(SlideLayoutType.TitleOnly)
            ?? pres.LayoutSlides[0];
        ISlide slide1 = pres.Slides[0];
        slide1.LayoutSlide = titleOnlyLayout;

        bool setTitle = false;
        foreach (IShape shape in slide1.Shapes)
        {
            if (shape is IAutoShape autoShape &&
                autoShape.Placeholder?.Type is PlaceholderType.Title or PlaceholderType.CenteredTitle)
            {
                autoShape.TextFrame.Text = "平台架構簡介";
                setTitle = true;
            }
        }

        if (!setTitle)
        {
            IAutoShape fallback = slide1.Shapes.AddAutoShape(ShapeType.Rectangle, 40, 20, 600, 60);
            fallback.AddTextFrame("平台架構簡介");
        }

        IAutoShape bodyShape = slide1.Shapes.AddAutoShape(ShapeType.Rectangle, 40, 110, 600, 200);
        bodyShape.AddTextFrame(string.Empty);
        bodyShape.TextFrame.Paragraphs.Clear();
        var p1 = new Paragraph { Text = "支援 PPT 與 PPTX" };
        p1.ParagraphFormat.Bullet.Type = BulletType.Symbol;
        var p2 = new Paragraph { Text = "支援跨平台投影片轉 PNG" };
        p2.ParagraphFormat.Bullet.Type = BulletType.Symbol;
        bodyShape.TextFrame.Paragraphs.Add(p1);
        bodyShape.TextFrame.Paragraphs.Add(p2);

        INotesSlide notesSlide = slide1.NotesSlideManager.AddNotesSlide();
        notesSlide.NotesTextFrame.Text = "講者補充：請強調跨平台無 System.Drawing 相依。";

        // Slide 2: Title + Merged Table + PictureFrame + Flowchart shape + Chart
        ISlide slide2 = pres.Slides.AddEmptySlide(titleOnlyLayout);
        foreach (IShape shape in slide2.Shapes)
        {
            if (shape is IAutoShape autoShape &&
                autoShape.Placeholder?.Type is PlaceholderType.Title or PlaceholderType.CenteredTitle)
            {
                autoShape.TextFrame.Text = "服務矩陣與流量圖";
            }
        }

        ITable table = slide2.Shapes.AddTable(40, 100, [150, 150, 150], [40, 40]);
        table[0, 0].TextFrame.Text = "合併欄位";
        table.MergeCells(table[0, 0], table[1, 0], allowSplitting: false);
        table[2, 0].TextFrame.Text = "備註";
        table[0, 1].TextFrame.Text = "Gateway";
        table[1, 1].TextFrame.Text = "99.9%";
        table[2, 1].TextFrame.Text = "Active";

        IPPImage ppImg = pres.Images.AddImage(samplePng);
        slide2.Shapes.AddPictureFrame(ShapeType.Rectangle, 40, 220, 160, 100, ppImg);
        slide2.Shapes.AddAutoShape(ShapeType.RightArrow, 220, 250, 80, 40);
        slide2.Shapes.AddChart(ChartType.ClusteredColumn, 320, 200, 320, 200);

        using var ms = new MemoryStream();
        pres.Save(ms, format);
        return ms.ToArray();
    }
}
