using System.Net;
using Lectio.Abstractions;
using Lectio.Chunking;
using Lectio.Extensions.DI;
using Xunit;

namespace Lectio.Extensions.DI.Tests;

public sealed class LectioPipelineProgressAndErrorTests
{
    [Fact]
    public async Task ProcessAsync_WithoutVision_ReportsParsingThenChunkingWithIncreasingPercent()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());
        var progress = new ListProgress();

        await using var stream = new MemoryStream([1]);
        PipelineResult result = await pipeline.ProcessAsync(stream, new ParseRequest("doc.txt"), null, progress, CancellationToken.None);

        Assert.NotEmpty(result.Chunks);
        Assert.NotEmpty(progress.Items);
        AssertMonotonic(progress.Items);
        Assert.Equal(LectioStage.Parsing, progress.Items[0].Stage);
        Assert.Equal(0, progress.Items[0].Percent);
        PipelineProgress last = progress.Items[^1];
        Assert.Equal(LectioStage.Chunking, last.Stage);
        Assert.Equal(100, last.Percent);
        Assert.Equal(result.Chunks.Count, last.Processed);
        Assert.Equal(result.Chunks.Count, last.Total);
        Assert.All(progress.Items, p => Assert.True(p.Stage is LectioStage.Parsing or LectioStage.Chunking));
        int firstChunking = progress.Items.FindIndex(static p => p.Stage == LectioStage.Chunking);
        Assert.All(progress.Items.Take(firstChunking), static p => Assert.Equal(LectioStage.Parsing, p.Stage));
    }

    [Fact]
    public async Task ProcessAsync_WithVision_ReportsProcessedOfTotalWithConcurrentWorkInOrder()
    {
        const int imageCount = 12;
        var doc = DocumentWithImages(imageCount);
        var vision = new StubVision(async (_, _, _) =>
        {
            await Task.Delay(Random.Shared.Next(1, 15));
            return new VisionResult("described");
        });
        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), vision);
        var progress = new ListProgress();

        await using var stream = new MemoryStream([1]);
        await pipeline.ProcessAsync(stream, new ParseRequest("doc.png") { EnableVision = true }, null, progress, CancellationToken.None);

        AssertMonotonic(progress.Items);
        List<PipelineProgress> visionReports = progress.Items.Where(static p => p.Total == imageCount && p.Stage == LectioStage.Parsing).ToList();
        Assert.Equal(imageCount, visionReports.Count);
        Assert.Equal(Enumerable.Range(1, imageCount), visionReports.Select(static p => p.Processed!.Value));
    }

    [Fact]
    public async Task ProcessAsync_WhenProgressReceiverThrows_ProcessingContinues()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());
        var progress = new ThrowingProgress();

        await using var stream = new MemoryStream([1]);
        PipelineResult result = await pipeline.ProcessAsync(stream, new ParseRequest("doc.txt"), null, progress, CancellationToken.None);

        Assert.NotEmpty(result.Chunks);
        Assert.True(progress.Calls > 0);
    }

    [Fact]
    public async Task ProcessAsync_WhenCancelledDuringVision_StopsReporting()
    {
        var doc = DocumentWithImages(3);
        using var cts = new CancellationTokenSource();
        var vision = new StubVision((_, _, _) =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult(new VisionResult("unreachable"));
        });
        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), vision);
        var progress = new ListProgress();

        await using var stream = new MemoryStream([1]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.png") { EnableVision = true }, null, progress, cts.Token));

        Assert.DoesNotContain(progress.Items, static p => p.Stage == LectioStage.Chunking);
        Assert.DoesNotContain(progress.Items, static p => p.Percent >= 100);
    }

    [Fact]
    public async Task ProcessAsync_WhenParserFails_StopsInParsingStage()
    {
        var pipeline = new LectioPipeline(
            [new StubParser(TextDocument(), failWith: new LectioException(LectioErrorCodes.CorruptedFile, "damaged", stage: LectioStage.Parsing))],
            new StructureAwareChunker());
        var progress = new ListProgress();

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt"), null, progress, CancellationToken.None));

        Assert.Equal(LectioErrorCodes.CorruptedFile, ex.Code);
        Assert.All(progress.Items, static p => Assert.Equal(LectioStage.Parsing, p.Stage));
    }

    [Fact]
    public async Task ProcessAsync_UnclassifiedParserException_BecomesParseFailedWithInnerException()
    {
        var original = new InvalidOperationException("secret document text");
        var pipeline = new LectioPipeline([new StubParser(TextDocument(), failWith: original)], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt")));

        Assert.Equal(LectioErrorCodes.ParseFailed, ex.Code);
        Assert.Equal(LectioStage.Parsing, ex.Stage);
        Assert.False(ex.IsTransient);
        Assert.Same(original, ex.InnerException);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessAsync_CallerStreamIoFailure_BecomesTransientParseFailedAtReading()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument(), failWith: new IOException("connection reset"))], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt")));

        Assert.Equal(LectioErrorCodes.ParseFailed, ex.Code);
        Assert.Equal(LectioStage.Reading, ex.Stage);
        Assert.True(ex.IsTransient);
        Assert.NotEqual(LectioErrorCodes.CorruptedFile, ex.Code);
    }

    [Fact]
    public async Task ProcessAsync_ChunkerFailure_BecomesParseFailedAtChunking()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new ThrowingChunker());
        var progress = new ListProgress();

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt"), null, progress, CancellationToken.None));

        Assert.Equal(LectioErrorCodes.ParseFailed, ex.Code);
        Assert.Equal(LectioStage.Chunking, ex.Stage);
        Assert.DoesNotContain(progress.Items, static p => p.Percent >= 100);
    }

    [Theory]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(EndOfStreamException))]
    public async Task ProcessAsync_ParserInternalUsageOrTruncationException_BecomesNonTransientParseFailedAtParsing(Type failure)
    {
        var original = (Exception)Activator.CreateInstance(failure, "inner detail")!;
        var pipeline = new LectioPipeline([new StubParser(TextDocument(), failWith: original)], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt")));

        Assert.Equal(LectioErrorCodes.ParseFailed, ex.Code);
        Assert.Equal(LectioStage.Parsing, ex.Stage);
        Assert.False(ex.IsTransient);
        Assert.Same(original, ex.InnerException);
    }

    [Fact]
    public async Task ProcessAsync_UnreadableStream_StillThrowsArgumentException()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());

        await using var stream = new WriteOnlyStream();
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt")));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task ProcessAsync_NonPositiveMaxFileSize_StillThrowsArgumentException(long limit)
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt") { MaxFileSizeBytes = limit }));
    }

    [Fact]
    public async Task ProcessAsync_ChunkerArgumentException_PropagatesUnchanged()
    {
        var failure = new ArgumentException("bad chunk options");
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new ThrowingChunker(failure));

        await using var stream = new MemoryStream([1]);
        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("doc.txt")));

        Assert.Same(failure, ex);
    }

    [Fact]
    public async Task ProcessAsync_ExtensionMissing_ThrowsUnsupportedFormat()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("README")));

        Assert.Equal(LectioErrorCodes.UnsupportedFormat, ex.Code);
    }

    [Fact]
    public async Task ParseOnlyAsync_UnsupportedExtension_ThrowsUnsupportedFormat()
    {
        var pipeline = new LectioPipeline([new StubParser(TextDocument())], new StructureAwareChunker());

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ParseOnlyAsync(stream, new ParseRequest("archive.7z")));

        Assert.Equal(LectioErrorCodes.UnsupportedFormat, ex.Code);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task ProcessAsync_AllVisionCallsFailWithoutOtherContent_ThrowsVisionUnavailable(HttpStatusCode? status, bool transient)
    {
        var doc = DocumentWithImages(2);
        var vision = new StubVision((_, _, _) =>
            throw new HttpRequestException("vision endpoint failure", inner: null, statusCode: status));
        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), vision);

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("scan.png") { EnableVision = true }));

        Assert.Equal(LectioErrorCodes.VisionUnavailable, ex.Code);
        Assert.Equal(transient, ex.IsTransient);
        Assert.Equal(LectioStage.Parsing, ex.Stage);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task ProcessAsync_VisionTimeout_IsTransient()
    {
        var vision = new StubVision((_, _, _) => throw new TimeoutException("timed out"));
        var pipeline = new LectioPipeline([new StubParser(DocumentWithImages(1))], new StructureAwareChunker(), vision);

        await using var stream = new MemoryStream([1]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("scan.png") { EnableVision = true }));

        Assert.Equal(LectioErrorCodes.VisionUnavailable, ex.Code);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task ProcessAsync_AllVisionCallsFailButDocumentHasText_DegradesToWarnings()
    {
        PipelineResult result = await RunWithVision(
            DocumentWithImages(2, includeText: true),
            static (_, _, _) => throw new HttpRequestException("boom"));

        Assert.Equal(2, result.Document.Warnings.Count(static w => w.Contains("Vision extraction failed", StringComparison.Ordinal)));
        Assert.NotEmpty(result.Chunks);
    }

    [Fact]
    public async Task ProcessAsync_SomeVisionCallsSucceed_DegradesToWarnings()
    {
        int call = 0;
        PipelineResult result = await RunWithVision(
            DocumentWithImages(2),
            (_, _, _) => Interlocked.Increment(ref call) == 1
                ? throw new HttpRequestException("boom")
                : Task.FromResult(new VisionResult("recognized text")));

        Assert.Single(result.Document.Warnings, static w => w.Contains("Vision extraction failed", StringComparison.Ordinal));
        Assert.NotEmpty(result.Chunks);
    }

    private static async Task<PipelineResult> RunWithVision(
        ParsedDocument doc,
        Func<ReadOnlyMemory<byte>, VisionTaskType, VisionContext?, Task<VisionResult>> handler)
    {
        var pipeline = new LectioPipeline([new StubParser(doc)], new StructureAwareChunker(), new StubVision(handler));
        await using var stream = new MemoryStream([1]);
        return await pipeline.ProcessAsync(stream, new ParseRequest("scan.png") { EnableVision = true });
    }

    private static void AssertMonotonic(IReadOnlyList<PipelineProgress> items)
    {
        for (int i = 1; i < items.Count; i++)
        {
            Assert.True(items[i].Percent >= items[i - 1].Percent, $"Percent decreased at index {i}.");
        }

        Assert.All(items, static p => Assert.InRange(p.Percent, 0, 100));
    }

    private static ParsedDocument TextDocument() => new()
    {
        FileName = "doc.txt",
        FileExtension = ".txt",
        DocumentKind = DocumentKind.Text,
        ParserName = "StubParser",
        Sections = [new DocumentSection { Blocks = [new ParagraphBlock("Hello progress reporting.")] }],
    };

    private static ParsedDocument DocumentWithImages(int count, bool includeText = false)
    {
        var blocks = new List<DocumentBlock>();
        if (includeText)
        {
            blocks.Add(new ParagraphBlock("Plain paragraph that survives vision failure."));
        }

        for (int i = 0; i < count; i++)
        {
            blocks.Add(new ImageBlock
            {
                MimeType = "image/png",
                RequiresVisionAnalysis = true,
                ImageBytesProvider = static _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 }),
            });
        }

        return new ParsedDocument
        {
            FileName = "scan.png",
            FileExtension = ".png",
            DocumentKind = DocumentKind.Image,
            ParserName = "StubParser",
            Sections = [new DocumentSection { Blocks = blocks }],
        };
    }

    private sealed class ListProgress : IProgress<PipelineProgress>
    {
        public List<PipelineProgress> Items { get; } = [];

        public void Report(PipelineProgress value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }

    private sealed class ThrowingProgress : IProgress<PipelineProgress>
    {
        public int Calls { get; private set; }

        public void Report(PipelineProgress value)
        {
            Calls++;
            throw new InvalidOperationException("receiver failure");
        }
    }

    private sealed class StubParser(ParsedDocument result, Exception? failWith = null) : IDocumentParser
    {
        public IReadOnlyList<string> SupportedExtensions => [result.FileExtension];

        public int Priority => 100;

        public ParserCapabilities Capabilities => ParserCapabilities.None;

        public Task<ParsedDocument> ParseAsync(
            Stream content,
            ParseRequest request,
            CancellationToken cancellationToken = default) =>
            failWith is null ? Task.FromResult(result) : Task.FromException<ParsedDocument>(failWith);
    }

    private sealed class ThrowingChunker(Exception? failure = null) : IDocumentChunker
    {
        public IReadOnlyList<DocumentChunk> Chunk(ParsedDocument document, ChunkOptions? options = null) =>
            throw failure ?? new InvalidOperationException("chunker failure");
    }

    private sealed class WriteOnlyStream : MemoryStream
    {
        public override bool CanRead => false;
    }

    private sealed class StubVision(
        Func<ReadOnlyMemory<byte>, VisionTaskType, VisionContext?, Task<VisionResult>> handler) : IVisionExtractor
    {
        public Task<VisionResult> ExtractAsync(
            ReadOnlyMemory<byte> imageBytes,
            VisionTaskType taskType,
            VisionContext? context = null,
            CancellationToken cancellationToken = default) => handler(imageBytes, taskType, context);
    }
}
