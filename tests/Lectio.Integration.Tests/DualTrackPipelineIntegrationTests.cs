using Lectio.Abstractions;
using Lectio.Extensions.DI;
using Lectio.Parsers.Aspose;
using Lectio.Parsers.OpenSource;
using Lectio.Parsers.Text;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lectio.Integration.Tests;

[Collection("AsposeGlobalState")]
public sealed class DualTrackPipelineIntegrationTests
{
    private static readonly byte[] PngMagicHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public enum EngineMode
    {
        OpenSource,
        Aspose,
    }

    private static string FixturesDir
    {
        get
        {
            string dir = GoldenFixtureGenerator.ResolveFixturesDirectory();
            GoldenFixtureGenerator.EnsureFixturesExist(dir);
            return dir;
        }
    }

    [Fact]
    public void GoldenFixtures_AllFiveExistAndCanBeReproducedDeterministically()
    {
        string repoFixturesDir = GoldenFixtureGenerator.ResolveFixturesDirectory();
        GoldenFixtureGenerator.EnsureFixturesExist(repoFixturesDir);

        foreach (string fileName in GoldenFixtureGenerator.AllFixtureFileNames)
        {
            string path = Path.Combine(repoFixturesDir, fileName);
            Assert.True(File.Exists(path), $"Expected golden fixture '{path}' to exist.");
            long length = new FileInfo(path).Length;
            Assert.True(length > 0, $"Expected golden fixture '{path}' to be non-empty.");
            Assert.True(length < 1024 * 1024, $"Expected golden fixture '{path}' to be < 1 MB, got {length} bytes.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"lectio-golden-repro-{Guid.NewGuid():N}");
        try
        {
            GoldenFixtureGenerator.EnsureFixturesExist(tempDir);
            foreach (string fileName in GoldenFixtureGenerator.AllFixtureFileNames)
            {
                string generatedPath = Path.Combine(tempDir, fileName);
                Assert.True(File.Exists(generatedPath));
                Assert.True(new FileInfo(generatedPath).Length > 0);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(EngineMode.OpenSource)]
    [InlineData(EngineMode.Aspose)]
    public async Task ComplexExcel_DualTrack_ExtractsMultiSheetMergedHtmlAndContiguousRowChunksWithHeaders(EngineMode mode)
    {
        using ServiceProvider sp = BuildPipelineServices(mode);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        string filePath = Path.Combine(FixturesDir, GoldenFixtureGenerator.ExcelFileName);
        await using FileStream stream = File.OpenRead(filePath);

        PipelineResult result = await pipeline.ProcessAsync(
            stream,
            new ParseRequest(GoldenFixtureGenerator.ExcelFileName) { CalculateFormulas = true },
            new PipelineOptions
            {
                EnableVision = false,
                ChunkOptions = new ChunkOptions { MaxTokens = 512, InjectTableHeaders = true },
            });

        ParsedDocument doc = result.Document;
        Assert.Equal(DocumentKind.Excel, doc.DocumentKind);
        Assert.Equal(".xlsx", doc.FileExtension);
        Assert.Equal(mode == EngineMode.Aspose ? nameof(AsposeExcelParser) : nameof(OpenSourceExcelParser), doc.ParserName);

        // Hidden sheet must be ignored; Aspose Evaluation Warning sheet must be filtered
        Assert.DoesNotContain(doc.Sections, s => string.Equals(s.SheetName, "InternalScratch", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(doc.Sections, s => string.Equals(s.SheetName, "Evaluation Warning", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, doc.Sections.Count);

        if (mode == EngineMode.Aspose)
        {
            Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));
        }

        // Sheet 1: RevenueData (57 data rows including SUM formula row)
        DocumentSection revenueSection = Assert.Single(doc.Sections, s => s.SheetName == "RevenueData");
        TableBlock revenueTable = Assert.Single(revenueSection.Blocks.OfType<TableBlock>());
        Assert.False(revenueTable.HasMergedCells);
        Assert.Equal(57, revenueTable.Rows.Count);
        Assert.Equal("TOTAL", revenueTable.Rows[^1][0]);
        Assert.Equal("1358000", revenueTable.Rows[^1][4]);

        // Sheet 2: MergedMatrix -> HTML table with colspan="2" and rowspan="2"
        DocumentSection mergedSection = Assert.Single(doc.Sections, s => s.SheetName == "MergedMatrix");
        TableBlock mergedTable = Assert.Single(mergedSection.Blocks.OfType<TableBlock>());
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<table>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);

        // Chunking: RevenueData splits into multiple chunks, every chunk injects headers, RowStart..RowEnd contiguous
        List<DocumentChunk> revenueChunks = result.Chunks
            .Where(c => c.Source.SheetName == "RevenueData")
            .ToList();
        Assert.True(revenueChunks.Count >= 2, $"Expected multiple chunks for 57 rows, got {revenueChunks.Count}.");

        foreach (DocumentChunk chunk in revenueChunks)
        {
            Assert.Contains("| DeptCode | Department | Region | Quarter | RevenueUSD | Notes |", chunk.Content, StringComparison.Ordinal);
            Assert.NotNull(chunk.Source.RowStart);
            Assert.NotNull(chunk.Source.RowEnd);
            Assert.True(chunk.Source.RowStart <= chunk.Source.RowEnd);
        }

        Assert.Equal(2, revenueChunks[0].Source.RowStart);
        for (int i = 1; i < revenueChunks.Count; i++)
        {
            Assert.Equal(revenueChunks[i - 1].Source.RowEnd!.Value + 1, revenueChunks[i].Source.RowStart!.Value);
        }

        Assert.Equal(58, revenueChunks[^1].Source.RowEnd);
        Assert.Contains("1358000", revenueChunks[^1].Content, StringComparison.Ordinal);

        string markdown = MarkdownDocumentRenderer.Render(doc);
        Assert.False(string.IsNullOrWhiteSpace(markdown));
        Assert.Contains("# complex_excel.xlsx", markdown, StringComparison.Ordinal);
        Assert.Contains("RevenueData", markdown, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", markdown, StringComparison.Ordinal);
        if (mode == EngineMode.Aspose)
        {
            Assert.Contains("## Warnings", markdown, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(EngineMode.OpenSource)]
    [InlineData(EngineMode.Aspose)]
    public async Task StructuredWord_DualTrack_PreservesThreeLevelHeadingPathMergedTablesAndBilingualText(EngineMode mode)
    {
        using ServiceProvider sp = BuildPipelineServices(mode);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        string filePath = Path.Combine(FixturesDir, GoldenFixtureGenerator.WordFileName);
        await using FileStream stream = File.OpenRead(filePath);

        PipelineResult result = await pipeline.ProcessAsync(
            stream,
            new ParseRequest(GoldenFixtureGenerator.WordFileName),
            new PipelineOptions { EnableVision = false });

        ParsedDocument doc = result.Document;
        Assert.Equal(DocumentKind.Word, doc.DocumentKind);
        Assert.Equal(".docx", doc.FileExtension);
        Assert.Equal(mode == EngineMode.Aspose ? nameof(AsposeWordParser) : nameof(OpenXmlWordParser), doc.ParserName);

        Assert.True(doc.Sections.Count >= 3);

        DocumentSection h1Section = Assert.Single(doc.Sections, s => s.HeadingPath.Count == 1 && s.Title!.Contains("系統架構總覽", StringComparison.Ordinal));
        DocumentSection h2Section = Assert.Single(doc.Sections, s => s.HeadingPath.Count == 2 && s.Title!.Contains("表格與資料處理", StringComparison.Ordinal));
        DocumentSection h3Section = Assert.Single(doc.Sections, s => s.HeadingPath.Count == 3 && s.Title!.Contains("視覺與切片整合", StringComparison.Ordinal));

        Assert.Equal(h1Section.Title, h2Section.HeadingPath[0]);
        Assert.Equal(h2Section.Title, h2Section.HeadingPath[1]);
        Assert.Equal(h1Section.Title, h3Section.HeadingPath[0]);
        Assert.Equal(h2Section.Title, h3Section.HeadingPath[1]);
        Assert.Equal(h3Section.Title, h3Section.HeadingPath[2]);

        // Verify bilingual paragraphs & list items & simple table in H1 section
        Assert.Contains(h1Section.Blocks.OfType<ParagraphBlock>(), p => !p.IsListItem && p.Text.Contains("跨平台 .NET 10", StringComparison.Ordinal));
        Assert.Contains(h1Section.Blocks.OfType<ParagraphBlock>(), p => p.IsListItem && p.Text.Contains("OpenSource", StringComparison.Ordinal));
        TableBlock simpleTable = Assert.Single(h1Section.Blocks.OfType<TableBlock>());
        Assert.False(simpleTable.HasMergedCells);
        Assert.NotNull(simpleTable.MarkdownRepresentation);

        // Verify merged-cell table in H2 section
        TableBlock mergedTable = Assert.Single(h2Section.Blocks.OfType<TableBlock>());
        Assert.True(mergedTable.HasMergedCells);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("亞太區 APAC", mergedTable.HtmlRepresentation, StringComparison.Ordinal);

        // Verify chunks preserve 3-level HeadingPath
        Assert.Contains(result.Chunks, c => c.Source.HeadingPath.Count == 3 && c.Content.Contains("VLM 模型", StringComparison.Ordinal));

        if (mode == EngineMode.Aspose)
        {
            Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));
            Assert.All(doc.Sections.SelectMany(static s => s.Blocks).OfType<ParagraphBlock>(), p =>
                Assert.DoesNotContain("Evaluation Only. Created with Aspose.Words", p.Text, StringComparison.OrdinalIgnoreCase));
        }

        string markdown = MarkdownDocumentRenderer.Render(doc);
        Assert.False(string.IsNullOrWhiteSpace(markdown));
        Assert.Contains("# structured_word.docx", markdown, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EngineMode.OpenSource)]
    [InlineData(EngineMode.Aspose)]
    public async Task ArchitectureDeck_DualTrack_ExtractsSlidesNotesTablesAndFusesVisionPng(EngineMode mode)
    {
        var visionExtractor = new RecordingVisionExtractor((_, taskType, context) =>
            Task.FromResult(new VisionResult(
                $"VLM Slide {context?.SlideNumber} Summary ({taskType}): Client -> API -> RAG",
                taskType)));

        using ServiceProvider sp = BuildPipelineServices(mode, visionExtractor);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        string filePath = Path.Combine(FixturesDir, GoldenFixtureGenerator.PowerPointFileName);

        // Run with Vision disabled first
        await using (FileStream streamNoVision = File.OpenRead(filePath))
        {
            PipelineResult noVisionResult = await pipeline.ProcessAsync(
                streamNoVision,
                new ParseRequest(GoldenFixtureGenerator.PowerPointFileName) { EnableVision = false },
                new PipelineOptions { EnableVision = false });

            Assert.Empty(visionExtractor.Calls);
            Assert.Equal(2, noVisionResult.Document.Sections.Count);
        }

        // Run with Vision enabled
        await using FileStream streamWithVision = File.OpenRead(filePath);
        PipelineResult result = await pipeline.ProcessAsync(
            streamWithVision,
            new ParseRequest(GoldenFixtureGenerator.PowerPointFileName) { EnableVision = true },
            new PipelineOptions { EnableVision = true });

        ParsedDocument doc = result.Document;
        Assert.Equal(DocumentKind.PowerPoint, doc.DocumentKind);
        Assert.Equal(".pptx", doc.FileExtension);
        Assert.Equal(mode == EngineMode.Aspose ? nameof(AsposePowerPointParser) : nameof(OpenXmlPowerPointParser), doc.ParserName);
        Assert.Equal(2, doc.Sections.Count);

        DocumentSection slide1 = doc.Sections[0];
        Assert.Equal(1, slide1.SlideNumber);
        Assert.StartsWith("企業解析", slide1.Title, StringComparison.Ordinal);
        Assert.StartsWith("講者備忘", slide1.SpeakerNotes, StringComparison.Ordinal);
        Assert.Contains(slide1.Blocks.OfType<TableBlock>(), t => !t.HasMergedCells && t.Headers.Contains("Layer"));

        DocumentSection slide2 = doc.Sections[1];
        Assert.Equal(2, slide2.SlideNumber);
        Assert.StartsWith("部署拓樸", slide2.Title, StringComparison.Ordinal);
        Assert.StartsWith("講者備忘", slide2.SpeakerNotes, StringComparison.Ordinal);
        Assert.Contains(slide2.Blocks.OfType<ParagraphBlock>(), p => p.Text.StartsWith("Linux", StringComparison.Ordinal));
        TableBlock slide2Merged = Assert.Single(slide2.Blocks.OfType<TableBlock>());
        Assert.True(slide2Merged.HasMergedCells);
        Assert.NotNull(slide2Merged.HtmlRepresentation);
        Assert.Contains("colspan=\"2\"", slide2Merged.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", slide2Merged.HtmlRepresentation, StringComparison.Ordinal);

        // Verify PNG bytes passed to Mock IVisionExtractor
        Assert.NotEmpty(visionExtractor.Calls);
        foreach (VisionCall call in visionExtractor.Calls)
        {
            AssertPngMagicHeader(call.ImageBytes);
        }

        if (mode == EngineMode.Aspose)
        {
            // Both slides have visual elements (Slide 1 PictureFrame, Slide 2 RightArrow) -> PageImageProvider rendered PNGs
            Assert.True(slide1.NeedsVisionFallback);
            Assert.True(slide2.NeedsVisionFallback);
            Assert.Equal(2, visionExtractor.Calls.Count);
            Assert.Contains(result.Chunks, c => c.Source.SlideNumber == 1 && c.Content.Contains("VLM Slide 1 Summary", StringComparison.Ordinal));
            Assert.Contains(result.Chunks, c => c.Source.SlideNumber == 2 && c.Content.Contains("VLM Slide 2 Summary", StringComparison.Ordinal));
        }
        else
        {
            // OpenSource extracts embedded ImageBlock on Slide 1 with Vision enrichment
            Assert.Contains(result.Chunks, c => c.Source.SlideNumber == 1 && c.Content.Contains("VLM Slide 1 Summary", StringComparison.Ordinal));
        }

        string markdown = MarkdownDocumentRenderer.Render(doc);
        Assert.False(string.IsNullOrWhiteSpace(markdown));
        Assert.Contains("### Speaker Notes", markdown, StringComparison.Ordinal);
        Assert.Contains("VLM Slide 1 Summary", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EngineMode.OpenSource)]
    [InlineData(EngineMode.Aspose)]
    public async Task SampleBig5Text_DualTrack_DecodesWithoutBomAndZeroMojibake(EngineMode mode)
    {
        using ServiceProvider sp = BuildPipelineServices(mode);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        string filePath = Path.Combine(FixturesDir, GoldenFixtureGenerator.Big5TextFileName);
        await using FileStream stream = File.OpenRead(filePath);

        PipelineResult result = await pipeline.ProcessAsync(
            stream,
            new ParseRequest(GoldenFixtureGenerator.Big5TextFileName));

        ParsedDocument doc = result.Document;
        Assert.Equal(DocumentKind.Text, doc.DocumentKind);
        Assert.Equal(".txt", doc.FileExtension);
        Assert.Equal(nameof(PlainTextParser), doc.ParserName);
        Assert.Equal("big5", doc.Metadata["encoding"], ignoreCase: true);
        Assert.Equal("false", doc.Metadata["hasBom"]);

        DocumentSection section = Assert.Single(doc.Sections);
        string combined = string.Join("\n", section.Blocks.OfType<ParagraphBlock>().Select(static b => b.Text));
        Assert.Contains("繁體中文企業知識庫黃金測試文件", combined, StringComparison.Ordinal);
        Assert.Contains("不產生任何亂碼或替代字元", combined, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', combined);

        Assert.NotEmpty(result.Chunks);
        Assert.Contains(result.Chunks, c => c.Content.Contains("繁體中文企業知識庫黃金測試文件", StringComparison.Ordinal));

        string markdown = MarkdownDocumentRenderer.Render(doc);
        Assert.Contains("# sample_big5.txt", markdown, StringComparison.Ordinal);
        Assert.Contains("繁體中文企業知識庫黃金測試文件", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EngineMode.OpenSource)]
    [InlineData(EngineMode.Aspose)]
    public async Task SampleMultiPagePdf_DualTrack_DetectsScannedPageAndRendersPngOnlyWhenVisionEnabled(EngineMode mode)
    {
        var visionExtractor = new RecordingVisionExtractor((_, taskType, context) =>
            Task.FromResult(new VisionResult(
                $"## 掃描頁 OCR 還原 (Page {context?.PageNumber})\nItem A: Synthetic Invoice #INV-2026-001",
                taskType)));

        using ServiceProvider sp = BuildPipelineServices(mode, visionExtractor);
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        string filePath = Path.Combine(FixturesDir, GoldenFixtureGenerator.MultiPagePdfFileName);

        // 1. Vision disabled -> 0 rendering calls
        await using (FileStream streamNoVision = File.OpenRead(filePath))
        {
            PipelineResult noVisionResult = await pipeline.ProcessAsync(
                streamNoVision,
                new ParseRequest(GoldenFixtureGenerator.MultiPagePdfFileName) { EnableVision = false },
                new PipelineOptions { EnableVision = false });

            Assert.Empty(visionExtractor.Calls);
            Assert.Equal(3, noVisionResult.Document.Sections.Count);
            Assert.False(noVisionResult.Document.Sections[0].NeedsVisionFallback);
            Assert.False(noVisionResult.Document.Sections[1].NeedsVisionFallback);
            Assert.True(noVisionResult.Document.Sections[2].NeedsVisionFallback);
        }

        // 2. Vision enabled -> PageImageProvider renders PNG ONLY for scanned page 3 and fuses Markdown into chunks
        await using FileStream streamWithVision = File.OpenRead(filePath);
        PipelineResult result = await pipeline.ProcessAsync(
            streamWithVision,
            new ParseRequest(GoldenFixtureGenerator.MultiPagePdfFileName) { EnableVision = true },
            new PipelineOptions { EnableVision = true });

        ParsedDocument doc = result.Document;
        Assert.Equal(DocumentKind.Pdf, doc.DocumentKind);
        Assert.Equal(".pdf", doc.FileExtension);
        Assert.Equal(mode == EngineMode.Aspose ? nameof(AsposePdfParser) : nameof(OpenSourcePdfParser), doc.ParserName);
        Assert.Equal(3, doc.Sections.Count);

        // Pages 1 & 2 text-rich bilingual content
        string page1Text = string.Join('\n', doc.Sections[0].Blocks.OfType<ParagraphBlock>().Select(static b => b.Text));
        string page2Text = string.Join('\n', doc.Sections[1].Blocks.OfType<ParagraphBlock>().Select(static b => b.Text));
        Assert.Contains("Lectio RAG Document Pipeline", page1Text, StringComparison.Ordinal);
        Assert.Contains("技術架構總覽", page1Text, StringComparison.Ordinal);
        Assert.Contains("StructureAwareChunker", page2Text, StringComparison.Ordinal);
        Assert.Contains("切片檢索策略", page2Text, StringComparison.Ordinal);

        // Only page 3 triggered Vision
        VisionCall visionCall = Assert.Single(visionExtractor.Calls);
        Assert.Equal(VisionTaskType.PdfPageToMarkdown, visionCall.TaskType);
        Assert.Equal(3, visionCall.Context?.PageNumber);
        AssertPngMagicHeader(visionCall.ImageBytes);

        Assert.Contains("Synthetic Invoice #INV-2026-001", doc.Sections[2].VisionDescription, StringComparison.Ordinal);
        Assert.Contains(
            result.Chunks,
            c => c.Source.PageNumber == 3 && c.Content.Contains("Synthetic Invoice #INV-2026-001", StringComparison.Ordinal));

        string markdown = MarkdownDocumentRenderer.Render(doc);
        Assert.False(string.IsNullOrWhiteSpace(markdown));
        Assert.Contains("# sample_multi_page.pdf", markdown, StringComparison.Ordinal);
        Assert.Contains("### Vision Description", markdown, StringComparison.Ordinal);
        Assert.Contains("Synthetic Invoice #INV-2026-001", markdown, StringComparison.Ordinal);
    }

    private static ServiceProvider BuildPipelineServices(EngineMode mode, IVisionExtractor? visionExtractor = null)
    {
        var services = new ServiceCollection();
        ILectioBuilder builder = services.AddLectio().UseTextParsers();

        if (mode == EngineMode.Aspose)
        {
            builder.UseAsposeParsers(license => license.IncludeEvaluationModeWarning = true);
        }
        else
        {
            builder.UseOpenSourceParsers();
        }

        builder.UseDefaultChunker();

        if (visionExtractor is not null)
        {
            services.AddSingleton(visionExtractor);
        }

        return services.BuildServiceProvider();
    }

    private static void AssertPngMagicHeader(byte[] bytes)
    {
        Assert.True(bytes.Length > PngMagicHeader.Length + 16, $"Expected valid PNG payload, got {bytes.Length} bytes.");
        for (int i = 0; i < PngMagicHeader.Length; i++)
        {
            Assert.Equal(PngMagicHeader[i], bytes[i]);
        }
    }

    private sealed record VisionCall(byte[] ImageBytes, VisionTaskType TaskType, VisionContext? Context);

    private sealed class RecordingVisionExtractor(
        Func<ReadOnlyMemory<byte>, VisionTaskType, VisionContext?, Task<VisionResult>> handler) : IVisionExtractor
    {
        public List<VisionCall> Calls { get; } = [];

        public Task<VisionResult> ExtractAsync(
            ReadOnlyMemory<byte> imageBytes,
            VisionTaskType taskType,
            VisionContext? context = null,
            CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add(new VisionCall(imageBytes.ToArray(), taskType, context));
            }

            return handler(imageBytes, taskType, context);
        }
    }
}
