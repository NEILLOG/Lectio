using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using Lectio.Abstractions;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Lectio.Parsers.OpenSource.Tests;

public sealed class OpenXmlPowerPointParserTests
{
    [Fact]
    public void MetadataProperties_MatchOpenSourceCapabilitiesAndPriority()
    {
        var parser = new OpenXmlPowerPointParser();

        Assert.Equal([".pptx"], parser.SupportedExtensions);
        Assert.Equal(100, parser.Priority);
        Assert.False(parser.Capabilities.SupportsPageRendering);
        Assert.False(parser.Capabilities.SupportsChartRendering);
        Assert.False(parser.Capabilities.SupportsLegacyFormats);
        Assert.False(parser.Capabilities.SupportsFormulaCalculation);
    }

    [Fact]
    public async Task ParseAsync_MultiSlidePptxWithTablesNotesAndImage_PreservesOrderAndContent()
    {
        byte[] pptxBytes = CreateTestPptx();
        using var stream = new MemoryStream(pptxBytes);
        var parser = new OpenXmlPowerPointParser();

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("deck.pptx"));

        Assert.Equal(DocumentKind.PowerPoint, doc.DocumentKind);
        Assert.Equal(".pptx", doc.FileExtension);
        Assert.Equal(nameof(OpenXmlPowerPointParser), doc.ParserName);
        Assert.Equal(2, doc.Sections.Count);

        // Slide 1
        DocumentSection slide1 = doc.Sections[0];
        Assert.Equal(1, slide1.SlideNumber);
        Assert.Equal("Q4 Architecture", slide1.Title);
        Assert.Equal("Speaker note for slide 1.", slide1.SpeakerNotes);

        ParagraphBlock bullet = Assert.IsType<ParagraphBlock>(slide1.Blocks[0]);
        Assert.Equal("Reduced latency by 40%", bullet.Text);
        Assert.True(bullet.IsListItem);

        TableBlock simpleTable = Assert.IsType<TableBlock>(slide1.Blocks[1]);
        Assert.False(simpleTable.HasMergedCells);
        Assert.Equal(["Metric", "Value"], simpleTable.Headers);
        Assert.Equal(["P99", "120ms"], simpleTable.Rows[0]);

        ImageBlock img = Assert.IsType<ImageBlock>(slide1.Blocks[2]);
        Assert.Equal("image/png", img.MimeType);
        Assert.Equal("Slide 1 diagram", img.AltText);
        Assert.NotNull(img.ImageBytesProvider);
        ReadOnlyMemory<byte> imgBytes = await img.ImageBytesProvider(CancellationToken.None);
        TestPngData.AssertPngHeader(imgBytes);

        // Slide 2
        DocumentSection slide2 = doc.Sections[1];
        Assert.Equal(2, slide2.SlideNumber);
        Assert.Equal("Roadmap", slide2.Title);
        Assert.Equal("Speaker note for slide 2.", slide2.SpeakerNotes);

        TableBlock mergedTable = Assert.IsType<TableBlock>(slide2.Blocks[0]);
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
    }

    private static byte[] CreateTestPptx()
    {
        using var ms = new MemoryStream();
        using (PresentationDocument presentationDoc = PresentationDocument.Create(ms, PresentationDocumentType.Presentation, autoSave: true))
        {
            PresentationPart presentationPart = presentationDoc.AddPresentationPart();
            presentationPart.Presentation = new Presentation(new SlideIdList());

            SlideMasterPart slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
            slideMasterPart.SlideMaster = new SlideMaster(new CommonSlideData(new ShapeTree()));
            SlideLayoutPart slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
            slideLayoutPart.SlideLayout = new SlideLayout(new CommonSlideData(new ShapeTree()));

            // Slide 1
            SlidePart slide1Part = AddSlide(presentationPart, slideLayoutPart, 256U);
            ShapeTree tree1 = slide1Part.Slide!.CommonSlideData!.ShapeTree!;
            tree1.AppendChild(CreateTextShape(2U, "Title", PlaceholderValues.Title, "Q4 Architecture", isBullet: false));
            tree1.AppendChild(CreateTextShape(3U, "Body", PlaceholderValues.Body, "Reduced latency by 40%", isBullet: true));
            tree1.AppendChild(CreateSimpleTableFrame(4U));

            ImagePart imgPart = slide1Part.AddImagePart(ImagePartType.Png);
            using (var imgStream = new MemoryStream(TestPngData.OneByOnePng))
            {
                imgPart.FeedData(imgStream);
            }

            string imgRelId = slide1Part.GetIdOfPart(imgPart);
            tree1.AppendChild(CreatePictureShape(5U, imgRelId, "Slide 1 diagram"));
            AddSpeakerNotes(slide1Part, "Speaker note for slide 1.");

            // Slide 2
            SlidePart slide2Part = AddSlide(presentationPart, slideLayoutPart, 257U);
            ShapeTree tree2 = slide2Part.Slide!.CommonSlideData!.ShapeTree!;
            tree2.AppendChild(CreateTextShape(2U, "Title", PlaceholderValues.CenteredTitle, "Roadmap", isBullet: false));
            tree2.AppendChild(CreateMergedTableFrame(3U));
            AddSpeakerNotes(slide2Part, "Speaker note for slide 2.");

            presentationPart.Presentation.Save();
        }

        return ms.ToArray();
    }

    private static SlidePart AddSlide(PresentationPart presentationPart, SlideLayoutPart layoutPart, uint slideId)
    {
        SlidePart slidePart = presentationPart.AddNewPart<SlidePart>();
        slidePart.AddPart(layoutPart);
        slidePart.Slide = new Slide(
            new CommonSlideData(
                new ShapeTree(
                    new NonVisualGroupShapeProperties(
                        new NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                        new NonVisualGroupShapeDrawingProperties(),
                        new ApplicationNonVisualDrawingProperties()),
                    new GroupShapeProperties(new A.TransformGroup()))));

        presentationPart.Presentation!.SlideIdList!.AppendChild(new SlideId
        {
            Id = slideId,
            RelationshipId = presentationPart.GetIdOfPart(slidePart),
        });

        return slidePart;
    }

    private static void AddSpeakerNotes(SlidePart slidePart, string noteText)
    {
        NotesSlidePart notesPart = slidePart.AddNewPart<NotesSlidePart>();
        notesPart.NotesSlide = new NotesSlide(
            new CommonSlideData(
                new ShapeTree(
                    new Shape(
                        new NonVisualShapeProperties(
                            new NonVisualDrawingProperties { Id = 1U, Name = "SlideImage" },
                            new NonVisualShapeDrawingProperties(),
                            new ApplicationNonVisualDrawingProperties(
                                new PlaceholderShape { Type = PlaceholderValues.SlideImage })),
                        new ShapeProperties()),
                    new Shape(
                        new NonVisualShapeProperties(
                            new NonVisualDrawingProperties { Id = 2U, Name = "Notes" },
                            new NonVisualShapeDrawingProperties(),
                            new ApplicationNonVisualDrawingProperties(
                                new PlaceholderShape { Type = PlaceholderValues.Body })),
                        new ShapeProperties(),
                        new TextBody(
                            new A.BodyProperties(),
                            new A.ListStyle(),
                            new A.Paragraph(new A.Run(new A.Text(noteText))))))));
    }

    private static Shape CreateTextShape(
        uint id,
        string name,
        PlaceholderValues placeholderType,
        string text,
        bool isBullet)
    {
        var paragraph = new A.Paragraph();
        if (isBullet)
        {
            paragraph.ParagraphProperties = new A.ParagraphProperties(new A.CharacterBullet { Char = "•" });
        }

        paragraph.AppendChild(new A.Run(new A.Text(text)));

        return new Shape(
            new NonVisualShapeProperties(
                new NonVisualDrawingProperties { Id = id, Name = name },
                new NonVisualShapeDrawingProperties(),
                new ApplicationNonVisualDrawingProperties(
                    new PlaceholderShape { Type = placeholderType })),
            new ShapeProperties(),
            new TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                paragraph));
    }

    private static P.Picture CreatePictureShape(uint id, string relId, string altText) =>
        new(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = "Picture", Description = altText },
                new P.NonVisualPictureDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(
                new A.Blip { Embed = relId },
                new A.Stretch(new A.FillRectangle())),
            new P.ShapeProperties());

    private static GraphicFrame CreateSimpleTableFrame(uint id)
    {
        var table = new A.Table(
            new A.TableProperties(),
            new A.TableGrid(new A.GridColumn { Width = 1000000L }, new A.GridColumn { Width = 1000000L }),
            new A.TableRow(CreateDrawingCell("Metric"), CreateDrawingCell("Value")) { Height = 370840L },
            new A.TableRow(CreateDrawingCell("P99"), CreateDrawingCell("120ms")) { Height = 370840L });

        return WrapTableInGraphicFrame(id, table);
    }

    private static GraphicFrame CreateMergedTableFrame(uint id)
    {
        var table = new A.Table(
            new A.TableProperties(),
            new A.TableGrid(
                new A.GridColumn { Width = 1000000L },
                new A.GridColumn { Width = 1000000L },
                new A.GridColumn { Width = 1000000L }),
            new A.TableRow(
                CreateDrawingCell("Phase", gridSpan: 2),
                CreateDrawingCell(string.Empty, hMerge: true),
                CreateDrawingCell("Status"))
            { Height = 370840L },
            new A.TableRow(
                CreateDrawingCell("2026", rowSpan: 2),
                CreateDrawingCell("H1"),
                CreateDrawingCell("Done"))
            { Height = 370840L },
            new A.TableRow(
                CreateDrawingCell(string.Empty, vMerge: true),
                CreateDrawingCell("H2"),
                CreateDrawingCell("Planned"))
            { Height = 370840L });

        return WrapTableInGraphicFrame(id, table);
    }

    private static GraphicFrame WrapTableInGraphicFrame(uint id, A.Table table) =>
        new(
            new NonVisualGraphicFrameProperties(
                new NonVisualDrawingProperties { Id = id, Name = "Table" },
                new NonVisualGraphicFrameDrawingProperties(),
                new ApplicationNonVisualDrawingProperties()),
            new Transform(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = 3000000L, Cy = 1000000L }),
            new A.Graphic(
                new A.GraphicData(table)
                {
                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/table",
                }));

    private static A.TableCell CreateDrawingCell(
        string text,
        int gridSpan = 1,
        int rowSpan = 1,
        bool hMerge = false,
        bool vMerge = false)
    {
        var cell = new A.TableCell(
            new A.TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                new A.Paragraph(new A.Run(new A.Text(text)))),
            new A.TableCellProperties());

        if (gridSpan > 1)
        {
            cell.GridSpan = gridSpan;
        }

        if (rowSpan > 1)
        {
            cell.RowSpan = rowSpan;
        }

        if (hMerge)
        {
            cell.HorizontalMerge = true;
        }

        if (vMerge)
        {
            cell.VerticalMerge = true;
        }

        return cell;
    }
}
