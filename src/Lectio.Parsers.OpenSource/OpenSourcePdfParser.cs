using System.Globalization;
using Lectio.Abstractions;
using Lectio.Parsers.OpenSource.Internal;
using PDFtoImage;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Parses PDF (<c>.pdf</c>) documents using <c>PdfPig</c> (Apache-2.0) for text extraction and
/// <c>PDFtoImage</c> (MIT) for deferred high-resolution PNG page rendering when vision fallback is required.
/// </summary>
public sealed class OpenSourcePdfParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".pdf"];

    private static readonly ParserCapabilities ParserCapabilitiesDeclaration = new()
    {
        SupportsPageRendering = true,
        SupportsChartRendering = false,
        SupportsLegacyFormats = false,
        SupportsFormulaCalculation = false,
    };

    private readonly OpenSourcePdfOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenSourcePdfParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional PDF parser options controlling thresholds, render DPI, and priority.</param>
    public OpenSourcePdfParser(OpenSourcePdfOptions? options = null)
    {
        _options = options ?? new OpenSourcePdfOptions();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    /// <inheritdoc />
    public int Priority => _options.Priority;

    /// <inheritdoc />
    public ParserCapabilities Capabilities => ParserCapabilitiesDeclaration;

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        long maxBytes = request.MaxFileSizeBytes ?? _options.MaxFileSizeBytes;
        byte[] pdfBytes = await StreamReadHelper
            .ReadBytesWithLimitAsync(content, maxBytes, request.FileName, cancellationToken)
            .ConfigureAwait(false);

        string extension = MetadataHelper.GetNormalizedExtension(request.FileName);
        var warnings = new List<string>();
        var extractedMeta = new List<KeyValuePair<string, string>>
        {
            new("fileSizeBytes", pdfBytes.Length.ToString(CultureInfo.InvariantCulture)),
        };

        IReadOnlyList<DocumentSection> sections;
        if (pdfBytes.Length == 0)
        {
            warnings.Add("PDF stream is empty (0 bytes).");
            sections = [];
        }
        else
        {
            var parsingOptions = new ParsingOptions();
            if (!string.IsNullOrEmpty(request.Password))
            {
                parsingOptions.Password = request.Password;
            }

            PdfDocument pdf;
            try
            {
                pdf = PdfDocument.Open(pdfBytes, parsingOptions);
            }
            catch (PdfDocumentEncryptedException ex)
            {
                throw ParseFailures.PasswordProtected("PDF", !string.IsNullOrEmpty(request.Password), ex);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or LectioException))
            {
                // The input is an in-memory copy, so any open failure means the bytes are not a readable PDF.
                throw ParseFailures.Corrupted("PDF", ex);
            }

            using (pdf)
            {
                try
                {
                    CollectPdfMetadata(pdf, extractedMeta);
                    sections = ExtractPages(pdf, pdfBytes, request.Password, cancellationToken);
                }
                catch (PdfDocumentFormatException ex)
                {
                    throw ParseFailures.Corrupted("PDF", ex);
                }
            }
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(request.Metadata, extractedMeta);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.Pdf,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(OpenSourcePdfParser),
        };
    }

    private static void CollectPdfMetadata(
        PdfDocument pdf,
        List<KeyValuePair<string, string>> metadata)
    {
        metadata.Add(new KeyValuePair<string, string>(
            "pageCount",
            pdf.NumberOfPages.ToString(CultureInfo.InvariantCulture)));

        DocumentInformation? info = pdf.Information;
        if (info is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(info.Title))
        {
            metadata.Add(new KeyValuePair<string, string>("title", info.Title));
        }

        if (!string.IsNullOrWhiteSpace(info.Author))
        {
            metadata.Add(new KeyValuePair<string, string>("author", info.Author));
        }

        if (!string.IsNullOrWhiteSpace(info.Subject))
        {
            metadata.Add(new KeyValuePair<string, string>("subject", info.Subject));
        }
    }

    private IReadOnlyList<DocumentSection> ExtractPages(
        PdfDocument pdf,
        byte[] pdfBytes,
        string? password,
        CancellationToken cancellationToken)
    {
        var sections = new List<DocumentSection>(pdf.NumberOfPages);
        int dpi = Math.Max(72, _options.RenderDpi);

        for (int pageNumber = 1; pageNumber <= pdf.NumberOfPages; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Page page = pdf.GetPage(pageNumber);
            string extractedText = ContentOrderTextExtractor.GetText(page) ?? string.Empty;
            int visibleChars = CountVisibleCharacters(extractedText);

            double widthInches = page.Width > 0 ? page.Width / 72.0 : 8.5;
            double heightInches = page.Height > 0 ? page.Height / 72.0 : 11.0;
            double areaSqInches = Math.Max(0.01, widthInches * heightInches);
            double textDensity = visibleChars / areaSqInches;

            bool needsVisionFallback = visibleChars < _options.MinVisibleCharactersPerPage ||
                                       textDensity < _options.MinTextDensity;

            IReadOnlyList<DocumentBlock> blocks = BuildParagraphBlocks(extractedText);
            int zeroBasedPageIndex = pageNumber - 1;

            sections.Add(new DocumentSection
            {
                PageNumber = pageNumber,
                Blocks = blocks,
                NeedsVisionFallback = needsVisionFallback,
                TextDensity = textDensity,
                VisionTaskType = VisionTaskType.PdfPageToMarkdown,
                PageImageMimeType = "image/png",
                PageImageProvider = ct => RenderPageToPng(pdfBytes, zeroBasedPageIndex, password, dpi, ct),
            });
        }

        return sections;
    }

    private static ValueTask<ReadOnlyMemory<byte>> RenderPageToPng(
        byte[] pdfBytes,
        int zeroBasedPageIndex,
        string? password,
        int dpi,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<ReadOnlyMemory<byte>>(cancellationToken);
        }

        if (OperatingSystem.IsWindows() ||
            OperatingSystem.IsLinux() ||
            OperatingSystem.IsMacOS() ||
            OperatingSystem.IsAndroidVersionAtLeast(31) ||
            OperatingSystem.IsIOSVersionAtLeast(13, 6) ||
            OperatingSystem.IsMacCatalystVersionAtLeast(13, 5))
        {
            using var pngStream = new MemoryStream();
            var renderOptions = new RenderOptions
            {
                Dpi = dpi,
            };

            Conversion.SavePng(
                pngStream,
                pdfBytes,
                new Index(zeroBasedPageIndex),
                password,
                renderOptions);

            return ValueTask.FromResult<ReadOnlyMemory<byte>>(pngStream.ToArray());
        }

        throw new PlatformNotSupportedException("PDFtoImage page rendering is not supported on the current operating system.");
    }

    private static int CountVisibleCharacters(string text)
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

    private static IReadOnlyList<DocumentBlock> BuildParagraphBlocks(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] rawParagraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var blocks = new List<DocumentBlock>(rawParagraphs.Length);
        foreach (string rawParagraph in rawParagraphs)
        {
            string trimmed = rawParagraph.Trim();
            if (trimmed.Length > 0)
            {
                blocks.Add(new ParagraphBlock(trimmed));
            }
        }

        return blocks;
    }
}
