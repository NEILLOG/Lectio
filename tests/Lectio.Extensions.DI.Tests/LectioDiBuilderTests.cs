using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Lectio.Abstractions;
using Lectio.Chunking;
using Lectio.Extensions.DI;
using Lectio.Parsers.Aspose;
using Lectio.Parsers.OpenSource;
using Lectio.Parsers.Text;
using Lectio.Vision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lectio.Extensions.DI.Tests;

public sealed class LectioDiBuilderTests
{
    [Fact]
    public void AddLectio_RegistersDefaultCoreServices_WithTryAddSemantics()
    {
        var services = new ServiceCollection();
        services.AddLectio();

        using ServiceProvider sp = services.BuildServiceProvider();

        Assert.IsType<HeuristicTokenCounter>(sp.GetRequiredService<ITokenCounter>());
        Assert.IsType<StructureAwareChunker>(sp.GetRequiredService<IDocumentChunker>());
        Assert.IsType<LectioPipeline>(sp.GetRequiredService<ILectioPipeline>());
    }

    [Fact]
    public void AddLectio_RespectsPreRegisteredCustomServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITokenCounter, CustomTokenCounter>();
        services.AddSingleton<IDocumentChunker, CustomChunker>();

        services.AddLectio();

        using ServiceProvider sp = services.BuildServiceProvider();

        Assert.IsType<CustomTokenCounter>(sp.GetRequiredService<ITokenCounter>());
        Assert.IsType<CustomChunker>(sp.GetRequiredService<IDocumentChunker>());
    }

    [Fact]
    public void BuilderOverrides_ReplaceTokenCounterChunkerAndVisionExtractor()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseOpenAiVision(o =>
            {
                o.Endpoint = "http://localhost:11434/v1";
                o.Model = "qwen2.5vl";
            })
            .UseTokenCounter<CustomTokenCounter>()
            .UseChunker<CustomChunker>()
            .UseVisionExtractor<CustomVisionExtractor>();

        using ServiceProvider sp = services.BuildServiceProvider();

        Assert.IsType<CustomTokenCounter>(sp.GetRequiredService<ITokenCounter>());
        Assert.IsType<CustomChunker>(sp.GetRequiredService<IDocumentChunker>());
        Assert.IsType<CustomVisionExtractor>(sp.GetRequiredService<IVisionExtractor>());
    }

    [Fact]
    public void UseOpenAiVision_RegistersOpenAiCompatibleVisionExtractor()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseOpenAiVision(o =>
            {
                o.Endpoint = "https://example.invalid/v1";
                o.Model = "gpt-4o-mini";
                o.ApiKey = "test-key";
                o.MaxConcurrency = 3;
            });

        using ServiceProvider sp = services.BuildServiceProvider();

        IVisionExtractor extractor = sp.GetRequiredService<IVisionExtractor>();
        Assert.IsType<OpenAiCompatibleVisionExtractor>(extractor);
        OpenAiVisionOptions options = sp.GetRequiredService<IOptions<OpenAiVisionOptions>>().Value;
        Assert.Equal("https://example.invalid/v1", options.Endpoint);
        Assert.Equal("gpt-4o-mini", options.Model);
        Assert.Equal(3, options.MaxConcurrency);
    }

    [Fact]
    public void CallingParserRegistrationsMultipleTimes_DoesNotDuplicateParsers()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseTextParsers()
            .UseTextParsers()
            .UseOpenSourceParsers()
            .UseOpenSourceParsers()
            .UseAsposeParsers()
            .UseAsposeParsers();

        using ServiceProvider sp = services.BuildServiceProvider();
        IDocumentParser[] parsers = sp.GetServices<IDocumentParser>().ToArray();

        // 3 Text + 4 OpenSource + 4 Aspose = 11 unique parser implementations
        Assert.Equal(11, parsers.Length);
    }

    [Fact]
    public async Task UseOpenSourceParsers_SelectsOpenXmlWordParser_ForDocx()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseTextParsers()
            .UseOpenSourceParsers();

        using ServiceProvider sp = services.BuildServiceProvider();
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        await using MemoryStream docxStream = CreateMinimalDocx("OpenSource test paragraph");
        ParsedDocument doc = await pipeline.ParseOnlyAsync(docxStream, new ParseRequest("Report.DOCX"));

        Assert.Equal(nameof(OpenXmlWordParser), doc.ParserName);
        Assert.Equal(".docx", doc.FileExtension);
    }

    [Fact]
    public async Task UseAsposeParsers_SelectsAsposeWordParser_AndSharesSingletonBootstrapper()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseTextParsers()
            .UseAsposeParsers(license => license.IncludeEvaluationModeWarning = true);

        using ServiceProvider sp = services.BuildServiceProvider();
        AsposeLicenseBootstrapper bootstrapper1 = sp.GetRequiredService<AsposeLicenseBootstrapper>();
        AsposeLicenseBootstrapper bootstrapper2 = sp.GetRequiredService<AsposeLicenseBootstrapper>();
        Assert.Same(bootstrapper1, bootstrapper2);

        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();
        await using MemoryStream docxStream = CreateMinimalDocx("Aspose test paragraph");
        ParsedDocument doc = await pipeline.ParseOnlyAsync(docxStream, new ParseRequest("report.docx"));

        Assert.Equal(nameof(AsposeWordParser), doc.ParserName);
        Assert.True(bootstrapper1.IsInitialized);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UseOpenSourceAndAsposeTogether_AsposeOverridesOpenSource_RegardlessOfOrder(bool asposeFirst)
    {
        var services = new ServiceCollection();
        ILectioBuilder builder = services.AddLectio().UseTextParsers();

        if (asposeFirst)
        {
            builder.UseAsposeParsers().UseOpenSourceParsers();
        }
        else
        {
            builder.UseOpenSourceParsers().UseAsposeParsers();
        }

        using ServiceProvider sp = services.BuildServiceProvider();
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        await using MemoryStream docxStream = CreateMinimalDocx("Priority override check");
        ParsedDocument docxDoc = await pipeline.ParseOnlyAsync(docxStream, new ParseRequest("priority.docx"));
        Assert.Equal(nameof(AsposeWordParser), docxDoc.ParserName);

        await using var mdStream = new MemoryStream(Encoding.UTF8.GetBytes("# Title\n\nBody text."));
        ParsedDocument mdDoc = await pipeline.ParseOnlyAsync(mdStream, new ParseRequest("notes.md"));
        Assert.Equal(nameof(PlainTextParser), mdDoc.ParserName);
    }

    [Fact]
    public async Task AddParser_HigherPriorityCustomParser_OverridesBuiltIn()
    {
        var services = new ServiceCollection();
        services.AddLectio()
            .UseTextParsers()
            .AddParser<HighPriorityMarkdownParser>();

        using ServiceProvider sp = services.BuildServiceProvider();
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("# Ignored"));
        ParsedDocument doc = await pipeline.ParseOnlyAsync(stream, new ParseRequest("custom.md"));

        Assert.Equal(nameof(HighPriorityMarkdownParser), doc.ParserName);
    }

    [Fact]
    public async Task ProcessAsync_UnsupportedExtension_ThrowsUnsupportedFormat()
    {
        var services = new ServiceCollection();
        services.AddLectio().UseTextParsers();

        using ServiceProvider sp = services.BuildServiceProvider();
        ILectioPipeline pipeline = sp.GetRequiredService<ILectioPipeline>();

        await using var stream = new MemoryStream([1, 2, 3]);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            pipeline.ProcessAsync(stream, new ParseRequest("archive.7z")));

        Assert.Equal(LectioErrorCodes.UnsupportedFormat, ex.Code);
        Assert.Equal(LectioStage.Parsing, ex.Stage);
        Assert.Contains(".7z", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static MemoryStream CreateMinimalDocx(string text)
    {
        var ms = new MemoryStream();
        using (WordprocessingDocument wordDoc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, true))
        {
            MainDocumentPart mainPart = wordDoc.AddMainDocumentPart();
            mainPart.Document = new Document(
                new Body(
                    new Paragraph(
                        new Run(
                            new Text(text)))));
            mainPart.Document.Save();
        }

        ms.Position = 0;
        return ms;
    }

    private sealed class CustomTokenCounter : ITokenCounter
    {
        public int CountTokens(string text) => text.Length;
    }

    private sealed class CustomChunker : IDocumentChunker
    {
        public IReadOnlyList<DocumentChunk> Chunk(ParsedDocument document, ChunkOptions? options = null) => [];
    }

    private sealed class CustomVisionExtractor : IVisionExtractor
    {
        public Task<VisionResult> ExtractAsync(
            ReadOnlyMemory<byte> imageBytes,
            VisionTaskType taskType,
            VisionContext? context = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new VisionResult("custom", taskType));
    }

    private sealed class HighPriorityMarkdownParser : IDocumentParser
    {
        public IReadOnlyList<string> SupportedExtensions => [".md"];
        public int Priority => 999;
        public ParserCapabilities Capabilities => ParserCapabilities.None;

        public Task<ParsedDocument> ParseAsync(
            Stream content,
            ParseRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ParsedDocument
            {
                FileName = request.FileName,
                FileExtension = ".md",
                DocumentKind = DocumentKind.Text,
                ParserName = nameof(HighPriorityMarkdownParser),
            });
    }
}
