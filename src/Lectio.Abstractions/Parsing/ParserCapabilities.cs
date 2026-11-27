namespace Lectio.Abstractions;

/// <summary>
/// Declares the optional advanced capabilities supported by an <see cref="IDocumentParser"/> implementation.
/// </summary>
public sealed record ParserCapabilities
{
    /// <summary>
    /// Gets a <see cref="ParserCapabilities"/> instance with all optional capabilities disabled.
    /// </summary>
    public static ParserCapabilities None { get; } = new();

    /// <summary>
    /// Indicates whether the parser can render document pages or slides to raster images via <see cref="DocumentSection.PageImageProvider"/>.
    /// </summary>
    public bool SupportsPageRendering { get; init; }

    /// <summary>
    /// Indicates whether the parser can extract and render embedded charts to images for vision analysis.
    /// </summary>
    public bool SupportsChartRendering { get; init; }

    /// <summary>
    /// Indicates whether the parser supports legacy binary Office formats (e.g. <c>.doc</c>, <c>.xls</c>, <c>.ppt</c>).
    /// </summary>
    public bool SupportsLegacyFormats { get; init; }

    /// <summary>
    /// Indicates whether the parser can recalculate spreadsheet formulas prior to extracting cell values.
    /// </summary>
    public bool SupportsFormulaCalculation { get; init; }
}
