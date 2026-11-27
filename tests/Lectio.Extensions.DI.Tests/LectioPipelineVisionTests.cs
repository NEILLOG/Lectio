using Lectio.Abstractions;
using Lectio.Chunking;
using Lectio.Extensions.DI;
using Xunit;

namespace Lectio.Extensions.DI.Tests;

public sealed class LectioPipelineVisionTests
{
    [Fact]
    public async Task ProcessAsync_WhenEnableVisionIsFalse_NeverInvokesDeferredProviders()
    {
        int pageProviderCalls = 0;
        int imageProviderCalls = 0;

        var doc = new ParsedDocument
        {
            FileName = "scanned.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            ParserName = "StubParser",
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 1,
                    NeedsVisionFallback = true,
                    PageImageMimeType = "image/png",
                    PageImageProvider = _ =>
                    {
                        Interlocked.Increment(ref pageProviderCalls);
                        return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 });
                    },
                    Blocks =
                    [
                        new ParagraphBlock("Existing text"),
                        new ImageBlock
                        {
                            Caption = "Diagram",
                            RequiresVisionAnalysis = true,
                            ImageBytesProvider = _ =>
                            {
                                Interlocked.Increment(ref imageProviderCalls);
                                return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 4, 5, 6 });
                            },
                        },
                    ],
                },
            ],
        };

        var visionExtractor = new RecordingVisionExtractor((_, _, _) =>
            Task.FromResult(new VisionResult("should-not-run")));
        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), visionExtractor);

        // First test request.EnableVision = false
        await using var stream1 = new MemoryStream([0]);
        PipelineResult result1 = await pipeline.ProcessAsync(stream1, new ParseRequest("scanned.pdf") { EnableVision = false });
        Assert.Equal(0, pageProviderCalls);
        Assert.Equal(0, imageProviderCalls);
        Assert.Empty(visionExtractor.Calls);
        Assert.Null(result1.Document.Sections[0].VisionDescription);

        // Second test PipelineOptions.EnableVision = false overriding request.EnableVision = true
        await using var stream2 = new MemoryStream([0]);
        PipelineResult result2 = await pipeline.ProcessAsync(
            stream2,
            new ParseRequest("scanned.pdf") { EnableVision = true },
            new PipelineOptions { EnableVision = false });
        Assert.Equal(0, pageProviderCalls);
        Assert.Equal(0, imageProviderCalls);
        Assert.Empty(visionExtractor.Calls);
        Assert.Null(result2.Document.Sections[0].VisionDescription);
    }

    [Fact]
    public async Task ProcessAsync_WhenEnableVisionIsTrue_EnrichesSectionsAndImagesAndFlowsIntoChunks()
    {
        int skippedPageCalls = 0;
        int skippedImageCalls = 0;

        var doc = new ParsedDocument
        {
            FileName = "deck.pptx",
            FileExtension = ".pptx",
            DocumentKind = DocumentKind.PowerPoint,
            ParserName = "StubParser",
            Sections =
            [
                new DocumentSection
                {
                    Title = "Architecture Overview",
                    SlideNumber = 1,
                    HeadingPath = ["Architecture Overview"],
                    NeedsVisionFallback = true,
                    VisionTaskType = VisionTaskType.SlideDiagramDescribe,
                    PageImageMimeType = "image/png",
                    SpeakerNotes = "Explain data flow",
                    PageImageProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 10, 20, 30 }),
                    Blocks =
                    [
                        new ParagraphBlock("Core services"),
                        new ImageBlock
                        {
                            Caption = "Revenue Chart",
                            MimeType = "image/png",
                            RequiresVisionAnalysis = true,
                            VisionTaskType = VisionTaskType.ChartSummary,
                            ImageBytesProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 40, 50, 60 }),
                        },
                        new ImageBlock
                        {
                            AltText = "Decorative logo",
                            RequiresVisionAnalysis = false,
                            ImageBytesProvider = _ =>
                            {
                                Interlocked.Increment(ref skippedImageCalls);
                                return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 70 });
                            },
                        },
                    ],
                },
                new DocumentSection
                {
                    Title = "Text Only Slide",
                    SlideNumber = 2,
                    NeedsVisionFallback = false,
                    PageImageProvider = _ =>
                    {
                        Interlocked.Increment(ref skippedPageCalls);
                        return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 99 });
                    },
                    Blocks = [new ParagraphBlock("Just plain bullet points")],
                },
            ],
        };

        var visionExtractor = new RecordingVisionExtractor((_, taskType, _) =>
            Task.FromResult(taskType switch
            {
                VisionTaskType.SlideDiagramDescribe => new VisionResult("架構流程圖：Client -> API -> DB", taskType),
                VisionTaskType.ChartSummary => new VisionResult("長條圖顯示 Q4 營收成長 35%", taskType),
                _ => new VisionResult("OCR", taskType),
            }));

        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), visionExtractor);

        await using var stream = new MemoryStream([1]);
        PipelineResult result = await pipeline.ProcessAsync(
            stream,
            new ParseRequest("deck.pptx") { EnableVision = true });

        Assert.Equal(0, skippedPageCalls);
        Assert.Equal(0, skippedImageCalls);
        Assert.Equal(2, visionExtractor.Calls.Count);

        DocumentSection slide1 = result.Document.Sections[0];
        Assert.Equal("架構流程圖：Client -> API -> DB", slide1.VisionDescription);

        ImageBlock enrichedChart = Assert.IsType<ImageBlock>(slide1.Blocks[1]);
        Assert.Equal("長條圖顯示 Q4 營收成長 35%", enrichedChart.VisionDescription);

        ImageBlock decorativeLogo = Assert.IsType<ImageBlock>(slide1.Blocks[2]);
        Assert.Null(decorativeLogo.VisionDescription);

        Assert.Contains(result.Chunks, c => c.Content.Contains("架構流程圖：Client -> API -> DB", StringComparison.Ordinal));
        Assert.Contains(result.Chunks, c => c.Content.Contains("長條圖顯示 Q4 營收成長 35%", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProcessAsync_WhenSinglePageVisionFails_RecordsWarningAndContinuesRemainingPages()
    {
        var doc = new ParsedDocument
        {
            FileName = "mixed.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            ParserName = "StubParser",
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 1,
                    NeedsVisionFallback = true,
                    VisionTaskType = VisionTaskType.PdfPageToMarkdown,
                    PageImageMimeType = "image/png",
                    PageImageProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 1 }),
                },
                new DocumentSection
                {
                    PageNumber = 2,
                    NeedsVisionFallback = true,
                    VisionTaskType = VisionTaskType.PdfPageToMarkdown,
                    PageImageMimeType = "image/png",
                    PageImageProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 2, 2 }),
                },
            ],
        };

        var visionExtractor = new RecordingVisionExtractor((_, _, context) =>
        {
            if (context?.PageNumber == 1)
            {
                throw new HttpRequestException("Simulated 502 Bad Gateway");
            }

            return Task.FromResult(new VisionResult("第二頁成功辨識文字", VisionTaskType.PdfPageToMarkdown));
        });

        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), visionExtractor);

        await using var stream = new MemoryStream([1]);
        PipelineResult result = await pipeline.ProcessAsync(
            stream,
            new ParseRequest("mixed.pdf"),
            new PipelineOptions { EnableVision = true });

        Assert.Null(result.Document.Sections[0].VisionDescription);
        Assert.Equal("第二頁成功辨識文字", result.Document.Sections[1].VisionDescription);
        Assert.Contains(result.Document.Warnings, w => w.Contains("page 1", StringComparison.OrdinalIgnoreCase) && w.Contains("502", StringComparison.Ordinal));
        Assert.Single(result.Chunks);
        Assert.Contains("第二頁成功辨識文字", result.Chunks[0].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessAsync_WhenVisionEnabledWithoutRegisteredExtractor_WarnsAndSkipsProviders()
    {
        int providerCalls = 0;
        var doc = new ParsedDocument
        {
            FileName = "scanned.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 1,
                    NeedsVisionFallback = true,
                    PageImageProvider = _ =>
                    {
                        Interlocked.Increment(ref providerCalls);
                        return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2 });
                    },
                },
            ],
        };

        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), visionExtractor: null);
        await using var stream = new MemoryStream([1]);

        PipelineResult result = await pipeline.ProcessAsync(stream, new ParseRequest("scanned.pdf") { EnableVision = true });

        Assert.Equal(0, providerCalls);
        Assert.Contains(result.Document.Warnings, w => w.Contains("IVisionExtractor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseOnlyAsync_RunsVisionEnrichmentWithoutChunking()
    {
        var doc = new ParsedDocument
        {
            FileName = "scan.png",
            FileExtension = ".png",
            DocumentKind = DocumentKind.Image,
            ParserName = "StubParser",
            Sections =
            [
                new DocumentSection
                {
                    Blocks =
                    [
                        new ImageBlock
                        {
                            MimeType = "image/png",
                            RequiresVisionAnalysis = true,
                            VisionTaskType = VisionTaskType.GeneralImageOcr,
                            ImageBytesProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 }),
                        },
                    ],
                },
            ],
        };

        var chunker = new FailingChunker();
        var vision = new RecordingVisionExtractor((_, _, _) =>
            Task.FromResult(new VisionResult("發票號碼 AB-12345678", VisionTaskType.GeneralImageOcr)));
        var pipeline = new LectioPipeline([new StubParser(doc)], chunker, vision);

        await using var stream = new MemoryStream([1]);
        ParsedDocument result = await pipeline.ParseOnlyAsync(stream, new ParseRequest("scan.png") { EnableVision = true });

        ImageBlock img = Assert.IsType<ImageBlock>(result.Sections[0].Blocks[0]);
        Assert.Equal("發票號碼 AB-12345678", img.VisionDescription);
    }

    [Fact]
    public async Task ProcessAsync_WhenCancellationRequested_PropagatesOperationCanceledException()
    {
        var doc = new ParsedDocument
        {
            FileName = "cancel.pdf",
            FileExtension = ".pdf",
            DocumentKind = DocumentKind.Pdf,
            Sections =
            [
                new DocumentSection
                {
                    PageNumber = 1,
                    NeedsVisionFallback = true,
                    PageImageProvider = _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2 }),
                },
            ],
        };

        using var cts = new CancellationTokenSource();
        var vision = new RecordingVisionExtractor((_, _, _) =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult(new VisionResult("unreachable"));
        });

        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), vision);

        await using var stream = new MemoryStream([1]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("cancel.pdf") { EnableVision = true }, cancellationToken: cts.Token));
    }

    private sealed class StubParser(ParsedDocument result) : IDocumentParser
    {
        public IReadOnlyList<string> SupportedExtensions => [result.FileExtension];
        public int Priority => 100;
        public ParserCapabilities Capabilities => ParserCapabilities.None;

        public Task<ParsedDocument> ParseAsync(
            Stream content,
            ParseRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class FailingChunker : IDocumentChunker
    {
        public IReadOnlyList<DocumentChunk> Chunk(ParsedDocument document, ChunkOptions? options = null) =>
            throw new InvalidOperationException("Chunker should not be invoked by ParseOnlyAsync.");
    }

    private sealed class RecordingVisionExtractor(
        Func<ReadOnlyMemory<byte>, VisionTaskType, VisionContext?, Task<VisionResult>> handler) : IVisionExtractor
    {
        public List<(VisionTaskType TaskType, VisionContext? Context)> Calls { get; } = [];

        public Task<VisionResult> ExtractAsync(
            ReadOnlyMemory<byte> imageBytes,
            VisionTaskType taskType,
            VisionContext? context = null,
            CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add((taskType, context));
            }

            return handler(imageBytes, taskType, context);
        }
    }
}
