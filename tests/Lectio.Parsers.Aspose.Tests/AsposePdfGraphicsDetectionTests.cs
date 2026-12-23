using Aspose.Pdf;
using Aspose.Pdf.Text;
using Lectio.Abstractions;
using Xunit;
using CellsSaveFormat = Aspose.Cells.SaveFormat;
using Chart = Aspose.Cells.Charts.Chart;
using ChartType = Aspose.Cells.Charts.ChartType;
using Graph = Aspose.Pdf.Drawing.Graph;
using GraphCircle = Aspose.Pdf.Drawing.Circle;
using GraphLine = Aspose.Pdf.Drawing.Line;
using GraphRectangle = Aspose.Pdf.Drawing.Rectangle;
using PdfPage = Aspose.Pdf.Page;
using PdfRectangle = Aspose.Pdf.Rectangle;
using Workbook = Aspose.Cells.Workbook;
using Worksheet = Aspose.Cells.Worksheet;

namespace Lectio.Parsers.Aspose.Tests;

/// <summary>
/// Vision-candidate detection for PDF pages that mix extractable text with raster images or vector graphics.
/// All samples are generated in memory and parsed without a license (Evaluation Mode, at most four pages each).
/// </summary>
[Collection("AsposeGlobalState")]
public sealed class AsposePdfGraphicsDetectionTests
{
    private static readonly string BodyText = string.Concat(Enumerable.Repeat(
        "Quarterly revenue grew steadily across all regions while operating costs stayed flat. ", 5));

    private static AsposeParserOptions Detect(AsposePdfGraphicsDetection mode = AsposePdfGraphicsDetection.All) =>
        new() { PdfGraphics = new AsposePdfGraphicsOptions { Mode = mode } };

    [Fact]
    public async Task MixedDocument_MarksOnlyRasterAndVectorFigurePages_WithPageNumbersAndReasons()
    {
        byte[] pdf = BuildPdf(
            TextOnly,
            AddRasterFigure,
            AddVectorChart,
            AddRulesAndBorderedTable);

        ParsedDocument doc = await ParseAsync(pdf, Detect());

        Assert.Equal([1, 2, 3, 4], doc.Sections.Select(s => s.PageNumber ?? 0));
        Assert.Equal([false, true, true, false], doc.Sections.Select(s => s.NeedsVisionFallback));
        Assert.All(doc.Sections, s =>
        {
            Assert.Equal(VisionTaskType.PdfPageToMarkdown, s.VisionTaskType);
            Assert.NotNull(s.PageImageProvider);
            Assert.Contains(s.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("Quarterly revenue", StringComparison.Ordinal));
        });
        Assert.Equal("All", doc.Metadata[AsposePdfParser.GraphicsDetectionMetadataKey]);
        Assert.Equal("2:raster-image;3:vector-paths+vector-bars", doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);

        ReadOnlyMemory<byte> png = await doc.Sections[2].PageImageProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(png);
    }

    [Fact]
    public async Task DefaultOptions_KeepTheEarlierBehavior_NoGraphicsCandidatesAndNoNewMetadata()
    {
        byte[] pdf = BuildPdf(TextOnly, AddRasterFigure, AddVectorChart, AddRulesAndBorderedTable);

        ParsedDocument doc = await ParseAsync(pdf, new AsposeParserOptions());

        Assert.All(doc.Sections, s => Assert.False(s.NeedsVisionFallback));
        Assert.False(doc.Metadata.ContainsKey(AsposePdfParser.GraphicsDetectionMetadataKey));
        Assert.False(doc.Metadata.ContainsKey(AsposePdfParser.VisionCandidatesMetadataKey));
        Assert.Equal(AsposePdfGraphicsDetection.None, new AsposeParserOptions().PdfGraphics.Mode);
    }

    [Fact]
    public async Task ScannedPage_StaysALowTextCandidateWithPageTranscriptionTask()
    {
        byte[] pdf = BuildPdf(ScannedOnly, TextOnly);
        AsposeParserOptions options = Detect();
        options.PdfGraphics.MixedPageVisionTaskType = VisionTaskType.ChartSummary;

        ParsedDocument doc = await ParseAsync(pdf, options);

        DocumentSection scanned = doc.Sections[0];
        Assert.Equal(1, scanned.PageNumber);
        Assert.True(scanned.NeedsVisionFallback);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, scanned.VisionTaskType);
        Assert.False(doc.Sections[1].NeedsVisionFallback);
        Assert.Equal("1:low-text", doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
    }

    [Fact]
    public async Task MixedPageVisionTaskType_IsAppliedToGraphicsCandidatesOnly()
    {
        byte[] pdf = BuildPdf(TextOnly, AddVectorChart);
        AsposeParserOptions options = Detect();
        options.PdfGraphics.MixedPageVisionTaskType = VisionTaskType.ChartSummary;

        ParsedDocument doc = await ParseAsync(pdf, options);

        Assert.Equal(VisionTaskType.PdfPageToMarkdown, doc.Sections[0].VisionTaskType);
        Assert.Equal(VisionTaskType.ChartSummary, doc.Sections[1].VisionTaskType);
    }

    [Theory]
    [InlineData(AsposePdfGraphicsDetection.RasterImages, "1:raster-image")]
    [InlineData(AsposePdfGraphicsDetection.VectorGraphics, "2:vector-paths+vector-bars")]
    public async Task Mode_SelectsWhichGraphicsAreInspected(AsposePdfGraphicsDetection mode, string expected)
    {
        byte[] pdf = BuildPdf(AddRasterFigure, AddVectorChart);

        ParsedDocument doc = await ParseAsync(pdf, Detect(mode));

        Assert.Equal(expected, doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
    }

    [Fact]
    public async Task SmallLogoAndSmallVectorIcon_AreIgnored()
    {
        byte[] pdf = BuildPdf(AddSmallLogo, AddSmallVectorIcon);

        ParsedDocument doc = await ParseAsync(pdf, Detect());

        Assert.All(doc.Sections, s => Assert.False(s.NeedsVisionFallback));
        Assert.False(doc.Metadata.ContainsKey(AsposePdfParser.VisionCandidatesMetadataKey));
    }

    [Fact]
    public async Task Thresholds_AreConfigurable()
    {
        byte[] pdf = BuildPdf(AddRasterFigure, AddVectorChart);
        AsposeParserOptions options = Detect();
        options.PdfGraphics.MinImageAreaRatio = 0.5;
        options.PdfGraphics.MinComplexSegments = 100;
        options.PdfGraphics.MinBarShapes = 10;

        ParsedDocument doc = await ParseAsync(pdf, options);

        Assert.All(doc.Sections, s => Assert.False(s.NeedsVisionFallback));
    }

    [Fact]
    public async Task BarChartAlone_IsDetectedByBarShapes_AndLineChartAlone_ByComplexPaths()
    {
        byte[] pdf = BuildPdf(AddBarsOnly, AddLineSeriesOnly);

        ParsedDocument doc = await ParseAsync(pdf, Detect(AsposePdfGraphicsDetection.VectorGraphics));

        Assert.Equal("1:vector-bars;2:vector-paths", doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
    }

    [Theory]
    [InlineData(ChartType.Column, "1:vector-bars")]
    [InlineData(ChartType.Line, "1:vector-paths")]
    [InlineData(ChartType.Pie, "1:vector-paths")]
    public async Task ExcelChartExportedToPdf_IsDetectedOnItsPage(ChartType chartType, string expected)
    {
        var workbook = new Workbook();
        Worksheet sheet = workbook.Worksheets[0];
        sheet.Cells["A1"].PutValue(BodyText);
        string[] quarters = ["Q1", "Q2", "Q3", "Q4", "Q5", "Q6"];
        double[] values = [12, 19, 7, 25, 16, 30];
        for (int i = 0; i < quarters.Length; i++)
        {
            sheet.Cells[i + 2, 0].PutValue(quarters[i]);
            sheet.Cells[i + 2, 1].PutValue(values[i]);
        }

        Chart chart = sheet.Charts[sheet.Charts.Add(chartType, 10, 0, 30, 8)];
        chart.NSeries.Add("B3:B8", true);
        chart.NSeries.CategoryData = "A3:A8";
        using var pdf = new MemoryStream();
        workbook.Save(pdf, CellsSaveFormat.Pdf);

        ParsedDocument doc = await ParseAsync(pdf.ToArray(), Detect(AsposePdfGraphicsDetection.VectorGraphics));

        Assert.Equal(expected, doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
        Assert.True(doc.Sections[0].NeedsVisionFallback);
        Assert.Equal(1, doc.Sections[0].PageNumber);
    }

    [Fact]
    public async Task ShadedTableHeaderAndZebraRows_AreNotTreatedAsBars()
    {
        byte[] pdf = BuildPdf(AddShadedTable);

        ParsedDocument doc = await ParseAsync(pdf, Detect());

        Assert.False(doc.Sections[0].NeedsVisionFallback);
    }

    [Fact]
    public async Task FullPageBackgroundImageBehindText_IsIgnoredByDefault_AndCountedWhenConfigured()
    {
        byte[] pdf = BuildPdf(AddFullPageBackground);

        ParsedDocument byDefault = await ParseAsync(pdf, Detect());
        AsposeParserOptions counting = Detect();
        counting.PdfGraphics.BackgroundImageAreaRatio = 1.1;
        ParsedDocument counted = await ParseAsync(pdf, counting);

        Assert.False(byDefault.Sections[0].NeedsVisionFallback);
        Assert.True(counted.Sections[0].NeedsVisionFallback);
    }

    [Fact]
    public async Task InvalidThresholds_AreRejectedBeforeParsing()
    {
        AsposeParserOptions options = Detect();
        options.PdfGraphics.MinImageAreaRatio = 2;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ParseAsync(BuildPdf(TextOnly), options));
    }

    [Fact]
    public async Task CanceledToken_ThrowsInsteadOfReportingCandidates()
    {
        byte[] pdf = BuildPdf(AddVectorChart);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AsposePdfParser(Detect()).ParseAsync(new MemoryStream(pdf), new ParseRequest("c.pdf"), cts.Token));
    }

    // ---- Known limits: these assert the current, imperfect outcome so a change in behavior is noticed. ----

    [Fact]
    public async Task KnownMiss_OutlineOnlyBarChart_IsNotDetected()
    {
        byte[] pdf = BuildPdf(AddOutlineOnlyBars);

        ParsedDocument doc = await ParseAsync(pdf, Detect());

        // Stroke-only axis-aligned rectangles are indistinguishable from table cells, so this chart is missed.
        Assert.False(doc.Sections[0].NeedsVisionFallback);
    }

    [Fact]
    public async Task KnownFalsePositive_DecorativeCircles_AreReportedAsVectorPaths()
    {
        byte[] pdf = BuildPdf(AddDecorativeCircles);

        ParsedDocument doc = await ParseAsync(pdf, Detect());

        // Curves carry no meaning by themselves; large decorative shapes look like a figure.
        Assert.True(doc.Sections[0].NeedsVisionFallback);
        Assert.Equal("1:vector-paths", doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
    }

    // ---- Sample builders ----

    private static async Task<ParsedDocument> ParseAsync(byte[] pdf, AsposeParserOptions options)
    {
        using var stream = new MemoryStream(pdf);
        return await new AsposePdfParser(options).ParseAsync(stream, new ParseRequest("sample.pdf"));
    }

    private static byte[] BuildPdf(params Action<PdfPage>[] pages)
    {
        using var document = new Document();
        foreach (Action<PdfPage> build in pages)
        {
            build(document.Pages.Add());
        }

        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static void TextOnly(PdfPage page) => page.Paragraphs.Add(new TextFragment(BodyText));

    private static void ScannedOnly(PdfPage page)
    {
        using var png = new MemoryStream(PngTestHelper.CreateSamplePng(400, 300, "Scanned"));
        page.AddImage(png, new PdfRectangle(50, 300, 550, 750), new PdfRectangle(0, 0, 400, 300), false);
    }

    private static void AddRasterFigure(PdfPage page)
    {
        TextOnly(page);
        using var png = new MemoryStream(PngTestHelper.CreateSamplePng(300, 200, "Figure"));
        page.AddImage(png, new PdfRectangle(100, 150, 400, 350), new PdfRectangle(0, 0, 300, 200), false);
    }

    private static void AddSmallLogo(PdfPage page)
    {
        TextOnly(page);
        using var png = new MemoryStream(PngTestHelper.CreateSamplePng(60, 30, "Logo"));
        page.AddImage(png, new PdfRectangle(500, 780, 560, 810), new PdfRectangle(0, 0, 60, 30), false);
    }

    private static void AddFullPageBackground(PdfPage page)
    {
        using var png = new MemoryStream(PngTestHelper.CreateSamplePng(300, 420, "Letterhead"));
        page.AddImage(png, new PdfRectangle(0, 0, 595, 842), new PdfRectangle(0, 0, 300, 420), false);
        TextOnly(page);
    }

    private static void AddVectorChart(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(400.0, 250.0);
        graph.Shapes.Add(new GraphLine([0f, 0f, 400f, 0f]));
        graph.Shapes.Add(new GraphLine([0f, 0f, 0f, 250f]));
        AddBars(graph, filled: true);
        graph.Shapes.Add(new GraphLine([20f, 50f, 110f, 120f, 200f, 90f, 290f, 200f, 380f, 170f]));
        var pie = new GraphCircle(330, 200, 30);
        pie.GraphInfo.FillColor = Color.Gold;
        graph.Shapes.Add(pie);
        page.Paragraphs.Add(graph);
    }

    private static void AddBarsOnly(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(400.0, 250.0);
        graph.Shapes.Add(new GraphLine([0f, 0f, 400f, 0f]));
        AddBars(graph, filled: true);
        page.Paragraphs.Add(graph);
    }

    private static void AddOutlineOnlyBars(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(400.0, 250.0);
        graph.Shapes.Add(new GraphLine([0f, 0f, 400f, 0f]));
        AddBars(graph, filled: false);
        page.Paragraphs.Add(graph);
    }

    private static void AddBars(Graph graph, bool filled)
    {
        Color[] colors = [Color.SteelBlue, Color.Orange, Color.SeaGreen, Color.IndianRed];
        for (int i = 0; i < colors.Length; i++)
        {
            var bar = new GraphRectangle(30 + (i * 90), 0, 50, 60 + (i * 40));
            bar.GraphInfo.Color = colors[i];
            if (filled)
            {
                bar.GraphInfo.FillColor = colors[i];
            }

            graph.Shapes.Add(bar);
        }
    }

    private static void AddLineSeriesOnly(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(400.0, 250.0);
        graph.Shapes.Add(new GraphLine([0f, 0f, 400f, 0f]));
        graph.Shapes.Add(new GraphLine([0f, 0f, 0f, 250f]));
        graph.Shapes.Add(new GraphLine([10f, 40f, 50f, 90f, 90f, 70f, 130f, 150f, 170f, 120f, 210f, 200f, 250f, 160f, 290f, 210f, 330f, 180f, 370f, 230f]));
        page.Paragraphs.Add(graph);
    }

    private static void AddSmallVectorIcon(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(20.0, 20.0);
        var dot = new GraphCircle(10, 10, 8);
        dot.GraphInfo.FillColor = Color.SteelBlue;
        graph.Shapes.Add(dot);
        graph.Shapes.Add(new GraphLine([2f, 2f, 18f, 18f]));
        page.Paragraphs.Add(graph);
    }

    private static void AddDecorativeCircles(PdfPage page)
    {
        TextOnly(page);
        var graph = new Graph(500.0, 200.0);
        for (int i = 0; i < 3; i++)
        {
            var circle = new GraphCircle(80 + (i * 170), 100, 60);
            circle.GraphInfo.FillColor = Color.LightGray;
            circle.GraphInfo.Color = Color.LightGray;
            graph.Shapes.Add(circle);
        }

        page.Paragraphs.Add(graph);
    }

    private static void AddRulesAndBorderedTable(PdfPage page)
    {
        TextOnly(page);
        page.Paragraphs.Add(Rule());
        var table = new Table { ColumnWidths = "120 160 120", DefaultCellBorder = new BorderInfo(BorderSide.All, 0.5f) };
        for (int r = 0; r < 6; r++)
        {
            Row row = table.Rows.Add();
            for (int c = 0; c < 3; c++)
            {
                row.Cells.Add($"r{r}c{c}");
            }
        }

        page.Paragraphs.Add(table);
        page.Paragraphs.Add(Rule());
    }

    private static void AddShadedTable(PdfPage page)
    {
        TextOnly(page);
        var table = new Table { ColumnWidths = "90 200 130", DefaultCellBorder = new BorderInfo(BorderSide.All, 0.5f) };
        for (int r = 0; r < 8; r++)
        {
            Row row = table.Rows.Add();
            if (r == 0)
            {
                row.BackgroundColor = Color.SteelBlue;
            }
            else if (r % 2 == 0)
            {
                row.BackgroundColor = Color.LightGray;
            }

            for (int c = 0; c < 3; c++)
            {
                row.Cells.Add($"r{r}c{c}");
            }
        }

        page.Paragraphs.Add(table);
    }

    private static Graph Rule()
    {
        var graph = new Graph(500.0, 10.0);
        graph.Shapes.Add(new GraphLine([0f, 5f, 500f, 5f]));
        return graph;
    }
}
