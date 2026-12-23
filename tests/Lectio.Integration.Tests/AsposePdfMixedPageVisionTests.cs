using Aspose.Pdf;
using Aspose.Pdf.Text;
using Lectio.Abstractions;
using Lectio.Extensions.DI;
using Lectio.Parsers.Aspose;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Graph = Aspose.Pdf.Drawing.Graph;
using GraphCircle = Aspose.Pdf.Drawing.Circle;
using GraphLine = Aspose.Pdf.Drawing.Line;
using GraphRectangle = Aspose.Pdf.Drawing.Rectangle;

namespace Lectio.Integration.Tests;

/// <summary>
/// A text page carrying a vector chart reaches the existing vision flow through the deferred page renderer,
/// with its page number, when PDF graphics detection is enabled.
/// </summary>
[Collection("AsposeGlobalState")]
public sealed class AsposePdfMixedPageVisionTests
{
    private static readonly string BodyText = string.Concat(Enumerable.Repeat(
        "Quarterly revenue grew steadily across all regions while operating costs stayed flat. ", 5));

    [Fact]
    public async Task VectorChartPage_IsRenderedAndSentToVisionWithItsPageNumber_OthersAreNot()
    {
        var extractor = new RecordingVisionExtractor(static (_, taskType, context) =>
            Task.FromResult(new VisionResult($"Bar chart summary for page {context?.PageNumber}", taskType)));

        using ServiceProvider sp = BuildServices(extractor);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        PipelineResult result = await pipeline.ProcessAsync(
            new MemoryStream(BuildThreePagePdf()),
            new ParseRequest("mixed.pdf") { EnableVision = true },
            new PipelineOptions { EnableVision = true });

        (byte[] image, VisionTaskType taskType, VisionContext? context) = Assert.Single(extractor.Calls);
        Assert.Equal(VisionTaskType.ChartSummary, taskType);
        Assert.Equal(2, context?.PageNumber);
        Assert.Equal("mixed.pdf", context?.FileName);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], image.Take(4));

        ParsedDocument doc = result.Document;
        Assert.Equal("2:vector-paths+vector-bars", doc.Metadata[AsposePdfParser.VisionCandidatesMetadataKey]);
        Assert.Equal("Bar chart summary for page 2", doc.Sections[1].VisionDescription);
        Assert.Null(doc.Sections[0].VisionDescription);
        Assert.Null(doc.Sections[2].VisionDescription);
        Assert.Contains(result.Chunks, c =>
            c.Source.PageNumber == 2 && c.Content.Contains("Bar chart summary for page 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VisionFailureOnACandidatePage_IsReportedAsAWarning_NotAsRecognizedContent()
    {
        var extractor = new RecordingVisionExtractor(static (_, _, _) =>
            throw new InvalidOperationException("vision backend unavailable"));

        using ServiceProvider sp = BuildServices(extractor);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        PipelineResult result = await pipeline.ProcessAsync(
            new MemoryStream(BuildThreePagePdf()),
            new ParseRequest("mixed.pdf") { EnableVision = true },
            new PipelineOptions { EnableVision = true });

        DocumentSection chartPage = result.Document.Sections[1];
        Assert.True(chartPage.NeedsVisionFallback);
        Assert.Null(chartPage.VisionDescription);
        Assert.Contains(result.Document.Warnings, w =>
            w.Contains("Vision extraction failed", StringComparison.Ordinal) &&
            w.Contains("vision backend unavailable", StringComparison.Ordinal));
        Assert.Contains(chartPage.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("Quarterly revenue", StringComparison.Ordinal));
    }

    private static ServiceProvider BuildServices(IVisionExtractor extractor)
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseAsposeParsers(configureParser: options =>
            {
                options.PdfGraphics.Mode = AsposePdfGraphicsDetection.All;
                options.PdfGraphics.MixedPageVisionTaskType = VisionTaskType.ChartSummary;
            })
            .UseDefaultChunker();
        services.AddSingleton(extractor);
        return services.BuildServiceProvider();
    }

    private static byte[] BuildThreePagePdf()
    {
        using var document = new Document();

        document.Pages.Add().Paragraphs.Add(new TextFragment(BodyText));

        Page chartPage = document.Pages.Add();
        chartPage.Paragraphs.Add(new TextFragment(BodyText));
        var graph = new Graph(400.0, 250.0);
        graph.Shapes.Add(new GraphLine([0f, 0f, 400f, 0f]));
        for (int i = 0; i < 4; i++)
        {
            var bar = new GraphRectangle(30 + (i * 90), 0, 50, 60 + (i * 40));
            bar.GraphInfo.FillColor = Color.SteelBlue;
            graph.Shapes.Add(bar);
        }

        graph.Shapes.Add(new GraphLine([20f, 50f, 110f, 120f, 200f, 90f, 290f, 200f, 380f, 170f]));
        var marker = new GraphCircle(330, 200, 30);
        marker.GraphInfo.FillColor = Color.Gold;
        graph.Shapes.Add(marker);
        chartPage.Paragraphs.Add(graph);

        Page tablePage = document.Pages.Add();
        tablePage.Paragraphs.Add(new TextFragment(BodyText));
        var table = new Table { ColumnWidths = "120 160 120", DefaultCellBorder = new BorderInfo(BorderSide.All, 0.5f) };
        for (int r = 0; r < 6; r++)
        {
            Row row = table.Rows.Add();
            for (int c = 0; c < 3; c++)
            {
                row.Cells.Add($"r{r}c{c}");
            }
        }

        tablePage.Paragraphs.Add(table);

        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private sealed class RecordingVisionExtractor(
        Func<ReadOnlyMemory<byte>, VisionTaskType, VisionContext?, Task<VisionResult>> handler) : IVisionExtractor
    {
        public List<(byte[] Image, VisionTaskType TaskType, VisionContext? Context)> Calls { get; } = [];

        public Task<VisionResult> ExtractAsync(
            ReadOnlyMemory<byte> imageBytes,
            VisionTaskType taskType,
            VisionContext? context = null,
            CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add((imageBytes.ToArray(), taskType, context));
            }

            return handler(imageBytes, taskType, context);
        }
    }
}
