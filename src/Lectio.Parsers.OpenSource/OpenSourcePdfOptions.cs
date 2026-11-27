namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Configuration options for <see cref="OpenSourcePdfParser"/> controlling text density thresholds,
/// deferred page rendering resolution, file size limits, and parser priority.
/// </summary>
public sealed record OpenSourcePdfOptions
{
    /// <summary>
    /// Default maximum allowed PDF input file size in bytes (50 MB).
    /// </summary>
    public const long DefaultMaxFileSizeBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Default minimum visible (non-whitespace) characters required on a PDF page before vision fallback is triggered.
    /// </summary>
    public const int DefaultMinVisibleCharactersPerPage = 40;

    /// <summary>
    /// Default minimum text density (visible characters per square inch) required before vision fallback is triggered.
    /// </summary>
    public const double DefaultMinTextDensity = 0.25;

    /// <summary>
    /// Default DPI used by <see cref="Lectio.Abstractions.DocumentSection.PageImageProvider"/> when rendering a PDF page to PNG.
    /// </summary>
    public const int DefaultRenderDpi = 200;

    /// <summary>
    /// Maximum allowed input stream size in bytes when <see cref="Lectio.Abstractions.ParseRequest.MaxFileSizeBytes"/>
    /// is not specified. Defaults to 50 MB.
    /// </summary>
    public long MaxFileSizeBytes { get; init; } = DefaultMaxFileSizeBytes;

    /// <summary>
    /// Priority value exposed by <see cref="OpenSourcePdfParser.Priority"/>. Defaults to <c>100</c>.
    /// </summary>
    public int Priority { get; init; } = 100;

    /// <summary>
    /// Minimum visible (non-whitespace) character count on a page to consider it a text-native page.
    /// Pages below this threshold are marked with <see cref="Lectio.Abstractions.DocumentSection.NeedsVisionFallback"/> = <see langword="true"/>.
    /// Defaults to <c>40</c>.
    /// </summary>
    public int MinVisibleCharactersPerPage { get; init; } = DefaultMinVisibleCharactersPerPage;

    /// <summary>
    /// Minimum text density (visible characters per square inch) on a page to consider it text-native.
    /// Pages below this threshold are marked with <see cref="Lectio.Abstractions.DocumentSection.NeedsVisionFallback"/> = <see langword="true"/>.
    /// Defaults to <c>0.25</c>.
    /// </summary>
    public double MinTextDensity { get; init; } = DefaultMinTextDensity;

    /// <summary>
    /// Rasterization resolution in DPI when rendering PDF pages via <see cref="Lectio.Abstractions.DocumentSection.PageImageProvider"/>.
    /// Defaults to <c>200</c>.
    /// </summary>
    public int RenderDpi { get; init; } = DefaultRenderDpi;
}
