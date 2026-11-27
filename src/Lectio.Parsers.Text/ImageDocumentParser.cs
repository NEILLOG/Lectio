using System.Collections.Frozen;
using System.Globalization;
using Lectio.Abstractions;
using Lectio.Parsers.Text.Internal;

namespace Lectio.Parsers.Text;

/// <summary>
/// Wraps standalone raster image files into a <see cref="ParsedDocument"/> containing an <see cref="ImageBlock"/>
/// configured for deferred byte reading and downstream vision OCR enrichment.
/// </summary>
public sealed class ImageDocumentParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions =
    [
        ".png",
        ".jpg",
        ".jpeg",
        ".webp",
        ".tiff",
        ".bmp",
    ];

    private static readonly FrozenDictionary<string, string> MimeTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".webp"] = "image/webp",
            [".tiff"] = "image/tiff",
            [".bmp"] = "image/bmp",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly TextParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="ImageDocumentParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits and priority.</param>
    public ImageDocumentParser(TextParserOptions? options = null)
    {
        _options = options ?? new TextParserOptions();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    /// <inheritdoc />
    public int Priority => _options.Priority;

    /// <inheritdoc />
    public ParserCapabilities Capabilities => ParserCapabilities.None;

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
        byte[] imageBytes = await StreamReadHelper
            .ReadBytesWithLimitAsync(content, maxBytes, request.FileName, cancellationToken)
            .ConfigureAwait(false);

        string extension = MetadataHelper.GetNormalizedExtension(request.FileName);
        string mimeType = MimeTypes.TryGetValue(extension, out string? mappedMime)
            ? mappedMime
            : request.ContentType ?? "application/octet-stream";

        var imageBlock = new ImageBlock
        {
            MimeType = mimeType,
            ImageBytesProvider = ct => ct.IsCancellationRequested
                ? ValueTask.FromCanceled<ReadOnlyMemory<byte>>(ct)
                : ValueTask.FromResult<ReadOnlyMemory<byte>>(imageBytes),
            RequiresVisionAnalysis = true,
            VisionTaskType = VisionTaskType.GeneralImageOcr,
        };

        IReadOnlyList<string> warnings = imageBytes.Length == 0
            ? ["Image stream is empty (0 bytes)."]
            : [];

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("mimeType", mimeType),
                new KeyValuePair<string, string>("fileSizeBytes", imageBytes.Length.ToString(CultureInfo.InvariantCulture)),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.Image,
            Metadata = metadata,
            Sections =
            [
                new DocumentSection
                {
                    Blocks = [imageBlock],
                },
            ],
            Warnings = warnings,
            ParserName = nameof(ImageDocumentParser),
        };
    }
}
