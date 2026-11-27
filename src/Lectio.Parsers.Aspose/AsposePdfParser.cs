using System.Globalization;
using System.Text.RegularExpressions;
using Aspose.Pdf;
using Aspose.Pdf.Devices;
using Aspose.Pdf.Text;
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

        using Document pdfDocument = LoadPdfDocument(rawBytes, request.FileName, request.Password);
        int renderDpi = Math.Clamp(_options.PdfRenderDpi, 72, 600);
        int totalPages = pdfDocument.Pages.Count;
        var sections = new List<DocumentSection>(totalPages);

        for (int pageNumber = 1; pageNumber <= totalPages; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                Page page = pdfDocument.Pages[pageNumber];
                DocumentSection section = ExtractPageSection(
                    page,
                    pageNumber,
                    rawBytes,
                    request.Password,
                    renderDpi);
                sections.Add(section);
            }
            catch (Exception ex) when (_licenseBootstrapper.IsEvaluationMode && pageNumber > 4)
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

    private DocumentSection ExtractPageSection(
        Page page,
        int pageNumber,
        byte[] rawBytes,
        string? password,
        int renderDpi)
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

        bool needsVisionFallback =
            nonWhitespaceChars < _options.PdfMinCharactersPerPage ||
            textDensity < _options.PdfScannedTextDensityThreshold;

        IReadOnlyList<DocumentBlock> blocks = SplitIntoParagraphBlocks(extractedText);
        int capturedPageNumber = pageNumber;

        return new DocumentSection
        {
            Title = $"Page {pageNumber}",
            PageNumber = pageNumber,
            Blocks = blocks,
            NeedsVisionFallback = needsVisionFallback,
            TextDensity = textDensity,
            VisionTaskType = VisionTaskType.PdfPageToMarkdown,
            PageImageMimeType = "image/png",
            PageImageProvider = ct => RenderPagePngAsync(
                rawBytes,
                password,
                capturedPageNumber,
                renderDpi,
                ct),
        };
    }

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
            throw new InvalidOperationException(
                $"Failed to open password-protected PDF '{fileName}': invalid or missing password.",
                ex);
        }
        catch (PdfException ex)
        {
            throw new InvalidOperationException(
                $"Failed to parse PDF '{fileName}': {ex.Message}",
                ex);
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
