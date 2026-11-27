using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Lectio.Abstractions;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Lectio.Parsers.OpenSource.Tests;

public sealed class OpenXmlWordParserTests
{
    [Fact]
    public void MetadataProperties_MatchOpenSourceCapabilitiesAndPriority()
    {
        var parser = new OpenXmlWordParser();

        Assert.Equal([".docx"], parser.SupportedExtensions);
        Assert.Equal(100, parser.Priority);
        Assert.False(parser.Capabilities.SupportsPageRendering);
        Assert.False(parser.Capabilities.SupportsChartRendering);
        Assert.False(parser.Capabilities.SupportsLegacyFormats);
        Assert.False(parser.Capabilities.SupportsFormulaCalculation);
    }

    [Fact]
    public async Task ParseAsync_ValidDocxWithHeadingsListsTablesAndImage_ExtractsFullStructure()
    {
        byte[] docxBytes = CreateRichTestDocx();
        using var stream = new MemoryStream(docxBytes);
        var parser = new OpenXmlWordParser();

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("architecture.docx"));

        Assert.Equal("architecture.docx", doc.FileName);
        Assert.Equal(".docx", doc.FileExtension);
        Assert.Equal(DocumentKind.Word, doc.DocumentKind);
        Assert.Equal(nameof(OpenXmlWordParser), doc.ParserName);
        Assert.Equal(3, doc.Sections.Count);

        // Section 1: Heading1 + paragraph + list item + simple table
        DocumentSection sec1 = doc.Sections[0];
        Assert.Equal("Chapter 1 Overview", sec1.Title);
        Assert.Equal(["Chapter 1 Overview"], sec1.HeadingPath);
        Assert.IsType<HeadingBlock>(sec1.Blocks[0]);
        Assert.Equal(1, ((HeadingBlock)sec1.Blocks[0]).Level);

        ParagraphBlock introPara = Assert.IsType<ParagraphBlock>(sec1.Blocks[1]);
        Assert.Equal("This is the introduction paragraph.", introPara.Text);
        Assert.False(introPara.IsListItem);

        ParagraphBlock bulletPara = Assert.IsType<ParagraphBlock>(sec1.Blocks[2]);
        Assert.Equal("First bullet item", bulletPara.Text);
        Assert.True(bulletPara.IsListItem);

        TableBlock simpleTable = Assert.IsType<TableBlock>(sec1.Blocks[3]);
        Assert.False(simpleTable.HasMergedCells);
        Assert.Null(simpleTable.HtmlRepresentation);
        Assert.NotNull(simpleTable.MarkdownRepresentation);
        Assert.Equal(["Service", "Owner"], simpleTable.Headers);
        Assert.Single(simpleTable.Rows);
        Assert.Equal(["Auth", "Platform"], simpleTable.Rows[0]);
        Assert.Contains("| Service | Owner |", simpleTable.MarkdownRepresentation, StringComparison.Ordinal);

        // Section 2: Heading2 + merged-cell table
        DocumentSection sec2 = doc.Sections[1];
        Assert.Equal("1.1 Merged Matrix", sec2.Title);
        Assert.Equal(["Chapter 1 Overview", "1.1 Merged Matrix"], sec2.HeadingPath);
        HeadingBlock h2 = Assert.IsType<HeadingBlock>(sec2.Blocks[0]);
        Assert.Equal(2, h2.Level);

        TableBlock mergedTable = Assert.IsType<TableBlock>(sec2.Blocks[1]);
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<table>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("<tbody>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("</table>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);

        // Section 3: Chinese Heading3 + embedded PNG image
        DocumentSection sec3 = doc.Sections[2];
        Assert.Equal("1.1.1 系統架構圖", sec3.Title);
        Assert.Equal(["Chapter 1 Overview", "1.1 Merged Matrix", "1.1.1 系統架構圖"], sec3.HeadingPath);
        HeadingBlock h3 = Assert.IsType<HeadingBlock>(sec3.Blocks[0]);
        Assert.Equal(3, h3.Level);

        ImageBlock imageBlock = Assert.IsType<ImageBlock>(sec3.Blocks[1]);
        Assert.Equal("image/png", imageBlock.MimeType);
        Assert.Equal("System diagram alt text", imageBlock.AltText);
        Assert.True(imageBlock.RequiresVisionAnalysis);
        Assert.NotNull(imageBlock.ImageBytesProvider);

        ReadOnlyMemory<byte> extractedPng = await imageBlock.ImageBytesProvider(CancellationToken.None);
        TestPngData.AssertPngHeader(extractedPng);
        Assert.Equal(TestPngData.OneByOnePng, extractedPng.ToArray());
    }

    private static byte[] CreateRichTestDocx()
    {
        using var ms = new MemoryStream();
        using (WordprocessingDocument doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, autoSave: true))
        {
            MainDocumentPart mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body());
            Body body = mainPart.Document.Body!;

            // Define styles including Chinese style name for Heading 3
            StyleDefinitionsPart stylePart = mainPart.AddNewPart<StyleDefinitionsPart>();
            stylePart.Styles = new Styles(
                new Style(
                    new StyleName { Val = "heading 1" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 0 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading1",
                },
                new Style(
                    new StyleName { Val = "heading 2" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 1 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading2",
                },
                new Style(
                    new StyleName { Val = "標題 3" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 2 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "CustomChineseH3",
                });

            // Heading 1
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                new Run(new Text("Chapter 1 Overview"))));

            // Body paragraph
            body.AppendChild(new Paragraph(
                new Run(new Text("This is the introduction paragraph."))));

            // Bulleted list item
            body.AppendChild(new Paragraph(
                new ParagraphProperties(
                    new NumberingProperties(
                        new NumberingLevelReference { Val = 0 },
                        new NumberingId { Val = 1 })),
                new Run(new Text("First bullet item"))));

            // Simple table
            body.AppendChild(new Table(
                new TableRow(
                    CreateWordCell("Service"),
                    CreateWordCell("Owner")),
                new TableRow(
                    CreateWordCell("Auth"),
                    CreateWordCell("Platform"))));

            // Heading 2
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading2" }),
                new Run(new Text("1.1 Merged Matrix"))));

            // Merged table: row 0 has colspan=2 on col 0..1 and col 2; row 1 & 2 have rowspan=2 on col 0
            body.AppendChild(new Table(
                new TableRow(
                    CreateWordCell("Group Info", gridSpan: 2),
                    CreateWordCell("Metric")),
                new TableRow(
                    CreateWordCell("Region A", verticalMerge: MergedCellValues.Restart),
                    CreateWordCell("Q1"),
                    CreateWordCell("100")),
                new TableRow(
                    CreateWordCell(string.Empty, verticalMerge: MergedCellValues.Continue),
                    CreateWordCell("Q2"),
                    CreateWordCell("120"))));

            // Chinese Heading 3
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "CustomChineseH3" }),
                new Run(new Text("1.1.1 系統架構圖"))));

            // Embedded PNG image
            ImagePart imagePart = mainPart.AddImagePart(ImagePartType.Png);
            using (var imgStream = new MemoryStream(TestPngData.OneByOnePng))
            {
                imagePart.FeedData(imgStream);
            }

            string relId = mainPart.GetIdOfPart(imagePart);
            body.AppendChild(new Paragraph(new Run(CreateImageDrawing(relId, "System diagram alt text"))));

            mainPart.Document.Save();
        }

        return ms.ToArray();
    }

    private static TableCell CreateWordCell(string text, int gridSpan = 1, MergedCellValues? verticalMerge = null)
    {
        var tcPr = new TableCellProperties();
        if (gridSpan > 1)
        {
            tcPr.AppendChild(new GridSpan { Val = gridSpan });
        }

        if (verticalMerge is not null)
        {
            tcPr.AppendChild(new VerticalMerge { Val = verticalMerge.Value });
        }

        return new TableCell(
            tcPr,
            new Paragraph(new Run(new Text(text))));
    }

    private static Drawing CreateImageDrawing(string relationshipId, string altText) =>
        new(
            new DW.Inline(
                new DW.Extent { Cx = 990000L, Cy = 792000L },
                new DW.DocProperties { Id = 1U, Name = "Diagram1", Description = altText },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0U, Name = "diagram.png", Description = altText },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = 990000L, Cy = 792000L }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture",
                    })));
}
