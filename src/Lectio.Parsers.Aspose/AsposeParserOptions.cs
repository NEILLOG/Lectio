namespace Lectio.Parsers.Aspose;

/// <summary>
/// Configuration options shared across parsers in <c>Lectio.Parsers.Aspose</c>.
/// </summary>
public sealed class AsposeParserOptions
{
    /// <summary>
    /// Default maximum allowed input file size in bytes (100 MB).
    /// </summary>
    public const long DefaultMaxFileSizeBytes = 100L * 1024 * 1024;

    /// <summary>
    /// Gets or sets the maximum allowed input stream size in bytes when
    /// <see cref="Lectio.Abstractions.ParseRequest.MaxFileSizeBytes"/> is not specified. Defaults to 100 MB.
    /// </summary>
    public long MaxFileSizeBytes { get; set; } = DefaultMaxFileSizeBytes;

    /// <summary>
    /// Gets or sets the parser selection priority exposed via <see cref="Lectio.Abstractions.IDocumentParser.Priority"/>.
    /// Defaults to <c>200</c> so enterprise Aspose parsers take precedence over open-source parsers (<c>100</c>).
    /// </summary>
    public int Priority { get; set; } = 200;

    /// <summary>
    /// Gets or sets the DPI used when rendering PDF pages to PNG via <see cref="Lectio.Abstractions.DocumentSection.PageImageProvider"/>.
    /// Defaults to <c>200</c>.
    /// </summary>
    public int PdfRenderDpi { get; set; } = 200;

    /// <summary>
    /// Gets or sets the minimum non-whitespace character density (characters per square PDF point)
    /// below which a PDF page is marked with <see cref="Lectio.Abstractions.DocumentSection.NeedsVisionFallback"/> = <see langword="true"/>.
    /// Defaults to <c>0.0001</c>.
    /// </summary>
    public double PdfScannedTextDensityThreshold { get; set; } = 0.0001;

    /// <summary>
    /// Gets or sets the minimum non-whitespace character count below which a PDF page is marked with
    /// <see cref="Lectio.Abstractions.DocumentSection.NeedsVisionFallback"/> = <see langword="true"/>.
    /// Defaults to <c>30</c>.
    /// </summary>
    public int PdfMinCharactersPerPage { get; set; } = 30;

    /// <summary>
    /// Gets or sets the raster-image and vector-graphics detection that additionally marks text-bearing PDF pages
    /// with <see cref="Lectio.Abstractions.DocumentSection.NeedsVisionFallback"/> = <see langword="true"/>.
    /// Disabled by default (<see cref="AsposePdfGraphicsOptions.Mode"/> = <see cref="AsposePdfGraphicsDetection.None"/>).
    /// </summary>
    public AsposePdfGraphicsOptions PdfGraphics { get; set; } = new();

    /// <summary>
    /// Gets or sets the scale factor applied when rendering PowerPoint slides to PNG via
    /// <see cref="Lectio.Abstractions.DocumentSection.PageImageProvider"/>. Defaults to <c>2.0</c>.
    /// </summary>
    public float SlideRenderScale { get; set; } = 2.0f;

    /// <summary>
    /// Gets or sets the DPI used when rendering Excel charts to PNG via <see cref="Lectio.Abstractions.ImageBlock.ImageBytesProvider"/>.
    /// Defaults to <c>200</c>.
    /// </summary>
    public int ExcelChartRenderDpi { get; set; } = 200;

    /// <summary>
    /// Gets or sets a value indicating whether hidden Excel worksheets should be parsed.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool IncludeHiddenWorksheets { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Word document headers and footers should be included as blocks.
    /// Defaults to <see langword="false"/> to avoid repeating page chrome across RAG chunks.
    /// </summary>
    public bool IncludeWordHeadersAndFooters { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Aspose Evaluation Mode watermark worksheets and banner lines
    /// should be automatically filtered from extracted content. Defaults to <see langword="true"/>.
    /// </summary>
    public bool FilterEvaluationWatermark { get; set; } = true;

    /// <summary>
    /// Gets or sets the default licensing and font configuration used when parsers are instantiated
    /// without an explicit <see cref="AsposeLicenseBootstrapper"/>.
    /// </summary>
    public AsposeLicenseOptions License { get; set; } = new();
}
