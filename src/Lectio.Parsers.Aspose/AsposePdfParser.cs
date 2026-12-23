using System.Globalization;
using System.Text.RegularExpressions;
using Aspose.Pdf;
using Aspose.Pdf.Devices;
using Aspose.Pdf.Text;
using PdfRectangle = Aspose.Pdf.Rectangle;
using Lectio.Abstractions;
using Lectio.Parsers.Aspose.Internal;

namespace Lectio.Parsers.Aspose;

/// <summary>
/// Enterprise PDF document parser powered by <c>Aspose.PDF.Drawing</c> supporting text extraction,
/// per-page text density analysis for scanned-page fallback detection, password-protected PDFs,
/// and deferred high-DPI PNG page rendering.
/// </summary>
public sealed partial class AsposePdfParser : IDocumentParser
{
    /// <summary>
    /// Document metadata key holding the enabled <see cref="AsposePdfGraphicsDetection"/> flags. Present only when
    /// <see cref="AsposePdfGraphicsOptions.Mode"/> is not <see cref="AsposePdfGraphicsDetection.None"/>.
    /// </summary>
    public const string GraphicsDetectionMetadataKey = "pdfGraphicsDetection";

    /// <summary>
    /// Document metadata key listing vision-candidate pages and why they were marked, for example
    /// <c>2:low-text;5:raster-image;7:vector-paths+vector-bars</c>. Reasons are <c>low-text</c>, <c>raster-image</c>,
    /// <c>vector-paths</c>, <c>vector-bars</c> and <c>vector-dense</c>. Present only when graphics detection is enabled
    /// and at least one page was marked.
    /// </summary>
    public const string VisionCandidatesMetadataKey = "pdfVisionCandidates";

    private static readonly IReadOnlyList<string> Extensions = [".pdf"];

    private static readonly ParserCapabilities ParserCaps = new()
    {
        SupportsPageRendering = true,
        SupportsChartRendering = false,
        SupportsLegacyFormats = false,
        SupportsFormulaCalculation = false,
    };

    private readonly AsposeParserOptions _options;
    private readonly AsposeLicenseBootstrapper _licenseBootstrapper;

    /// <summary>
    /// Initializes a new instance of <see cref="AsposePdfParser"/>.
    /// </summary>
    /// <param name="options">Optional parser configuration controlling size limits, priority, render DPI, and text density thresholds.</param>
    /// <param name="licenseBootstrapper">Optional shared license and font bootstrapper.</param>
    public AsposePdfParser(
        AsposeParserOptions? options = null,
        AsposeLicenseBootstrapper? licenseBootstrapper = null)
    {
        _options = options ?? new AsposeParserOptions();
        _licenseBootstrapper = licenseBootstrapper ?? new AsposeLicenseBootstrapper(_options.License);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    /// <inheritdoc />
    public int Priority => _options.Priority;

    /// <inheritdoc />
    public ParserCapabilities Capabilities => ParserCaps;

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _licenseBootstrapper.EnsureInitialized();

        long maxBytes = request.MaxFileSizeBytes ?? _options.MaxFileSizeBytes;
        byte[] rawBytes = await StreamReadHelper
            .ReadBytesWithLimitAsync(content, maxBytes, request.FileName, cancellationToken)
            .ConfigureAwait(false);

        var warnings = new List<string>();
        EvaluationWatermarkHelper.AppendInitializationWarnings(_licenseBootstrapper, warnings);

        AsposePdfGraphicsOptions graphics = _options.PdfGraphics ?? new AsposePdfGraphicsOptions();
        bool detectGraphics = graphics.Mode != AsposePdfGraphicsDetection.None;
        if (detectGraphics)
        {
            graphics.Validate();
        }

        using Document pdfDocument = LoadPdfDocument(rawBytes, request.FileName, request.Password);
        int renderDpi = Math.Clamp(_options.PdfRenderDpi, 72, 600);
        int totalPages = pdfDocument.Pages.Count;
        var sections = new List<DocumentSection>(totalPages);
        var candidates = new List<string>();

        for (int pageNumber = 1; pageNumber <= totalPages; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                Page page = pdfDocument.Pages[pageNumber];
                (DocumentSection section, PdfVisionCandidateReasons reasons) = ExtractPageSection(
                    page,
                    pageNumber,
                    rawBytes,
                    request.Password,
                    renderDpi,
                    detectGraphics ? graphics : null,
                    request.FileName,
                    warnings,
                    cancellationToken);
                sections.Add(section);
                if (reasons != PdfVisionCandidateReasons.None)
                {
                    candidates.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{pageNumber}:{PdfGraphicsInspector.Describe(reasons)}"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException && _licenseBootstrapper.IsEvaluationMode && pageNumber > 4)
            {
                EvaluationWatermarkHelper.AddUniqueWarning(
                    warnings,
                    $"Stopped reading beyond page {pageNumber - 1} of '{request.FileName}' due to Aspose.PDF Evaluation Mode limits: {ex.Message}");
                break;
            }
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("title", pdfDocument.Info.Title ?? string.Empty),
                new KeyValuePair<string, string>("author", pdfDocument.Info.Author ?? string.Empty),
                new KeyValuePair<string, string>("pageCount", totalPages.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>(GraphicsDetectionMetadataKey, detectGraphics ? graphics.Mode.ToString() : string.Empty),
                new KeyValuePair<string, string>(VisionCandidatesMetadataKey, detectGraphics ? string.Join(';', candidates) : string.Empty),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = MetadataHelper.GetNormalizedExtension(request.FileName),
            DocumentKind = DocumentKind.Pdf,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(AsposePdfParser),
        };
    }

    private (DocumentSection Section, PdfVisionCandidateReasons Reasons) ExtractPageSection(
        Page page,
        int pageNumber,
        byte[] rawBytes,
        string? password,
        int renderDpi,
        AsposePdfGraphicsOptions? graphics,
        string fileName,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var absorber = new TextAbsorber(
            new TextExtractionOptions(TextExtractionOptions.TextFormattingMode.Pure));
        page.Accept(absorber);

        string extractedText = (absorber.Text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        if (_options.FilterEvaluationWatermark)
        {
            extractedText = EvaluationWatermarkHelper.StripEvaluationWatermarkLines(extractedText);
        }

        extractedText = extractedText.Trim();

        double width = Math.Max(1.0, page.Rect.Width);
        double height = Math.Max(1.0, page.Rect.Height);
        double area = width * height;
        int nonWhitespaceChars = CountNonWhitespace(extractedText);
        double textDensity = nonWhitespaceChars / area;

        bool lowText =
            nonWhitespaceChars < _options.PdfMinCharactersPerPage ||
            textDensity < _options.PdfScannedTextDensityThreshold;

        PdfVisionCandidateReasons reasons = lowText ? PdfVisionCandidateReasons.LowText : PdfVisionCandidateReasons.None;
        VisionTaskType visionTaskType = VisionTaskType.PdfPageToMarkdown;
        if (!lowText && graphics is not null)
        {
            PdfVisionCandidateReasons graphicReasons = DetectGraphics(page, pageNumber, graphics, fileName, warnings, cancellationToken);
            if (graphicReasons != PdfVisionCandidateReasons.None)
            {
                reasons |= graphicReasons;
                visionTaskType = graphics.MixedPageVisionTaskType;
            }
        }

        IReadOnlyList<DocumentBlock> blocks = SplitIntoParagraphBlocks(extractedText);
        int capturedPageNumber = pageNumber;

        var section = new DocumentSection
        {
            Title = $"Page {pageNumber}",
            PageNumber = pageNumber,
            Blocks = blocks,
            NeedsVisionFallback = reasons != PdfVisionCandidateReasons.None,
            TextDensity = textDensity,
            VisionTaskType = visionTaskType,
            PageImageMimeType = "image/png",
            PageImageProvider = ct => RenderPagePngAsync(
                rawBytes,
                password,
                capturedPageNumber,
                renderDpi,
                ct),
        };

        return (section, reasons);
    }

    private static PdfVisionCandidateReasons DetectGraphics(
        Page page,
        int pageNumber,
        AsposePdfGraphicsOptions graphics,
        string fileName,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        PdfRectangle pageRect = page.Rect;
        PdfVisionCandidateReasons reasons = PdfVisionCandidateReasons.None;

        if (graphics.Mode.HasFlag(AsposePdfGraphicsDetection.RasterImages))
        {
            try
            {
                reasons |= PdfGraphicsInspector.InspectRasterImages(page, pageRect, pageHasEnoughText: true, graphics, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add(DetectionFailedWarning("Raster image", pageNumber, fileName, ex));
            }
        }

        if (graphics.Mode.HasFlag(AsposePdfGraphicsDetection.VectorGraphics))
        {
            try
            {
                reasons |= PdfGraphicsInspector.InspectVectorGraphics(page, pageRect, graphics, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add(DetectionFailedWarning("Vector graphics", pageNumber, fileName, ex));
            }
        }

        return reasons;
    }

    private static string DetectionFailedWarning(string kind, int pageNumber, string fileName, Exception ex) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{kind} detection failed on page {pageNumber} of '{fileName}' ({ex.GetType().Name}: {ex.Message}); the page was not marked as a vision candidate for that reason.");

    private static Document LoadPdfDocument(byte[] rawBytes, string fileName, string? password)
    {
        try
        {
            var ms = new MemoryStream(rawBytes, writable: false);
            return string.IsNullOrEmpty(password)
                ? new Document(ms)
                : new Document(ms, password);
        }
        catch (InvalidPasswordException ex)
        {
            throw ParseFailures.PasswordProtected("PDF", !string.IsNullOrEmpty(password), ex);
        }
        catch (Exception ex) when (ParseFailures.IsLoadFailure(ex))
        {
            throw ParseFailures.Corrupted("PDF", ex);
        }
    }

    private static ValueTask<ReadOnlyMemory<byte>> RenderPagePngAsync(
        byte[] rawBytes,
        string? password,
        int pageNumber,
        int dpi,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using Document pdfDocument = LoadPdfDocument(rawBytes, "pdf-page-render", password);
        if (pageNumber < 1 || pageNumber > pdfDocument.Pages.Count)
        {
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        var pngDevice = new PngDevice(new Resolution(dpi));
        using var outMs = new MemoryStream();
        pngDevice.Process(pdfDocument.Pages[pageNumber], outMs);
        return ValueTask.FromResult<ReadOnlyMemory<byte>>(outMs.ToArray());
    }

    private static IReadOnlyList<DocumentBlock> SplitIntoParagraphBlocks(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string[] rawParagraphs = ParagraphSplitRegex().Split(text);
        var blocks = new List<DocumentBlock>(rawParagraphs.Length);

        foreach (string rawParagraph in rawParagraphs)
        {
            string normalized = rawParagraph.Trim();
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                blocks.Add(new ParagraphBlock(normalized));
            }
        }

        return blocks;
    }

    private static int CountNonWhitespace(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                count++;
            }
        }

        return count;
    }

    [GeneratedRegex(@"\n\s*\n", RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphSplitRegex();
}
