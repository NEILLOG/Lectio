using Lectio.Abstractions;

namespace Lectio.Parsers.Aspose;

/// <summary>
/// Selects which kinds of page graphics <see cref="AsposePdfParser"/> inspects to mark text-bearing PDF pages
/// as vision candidates, in addition to the always-on low-text (scanned page) check.
/// </summary>
[Flags]
public enum AsposePdfGraphicsDetection
{
    /// <summary>
    /// No graphics inspection; only the low-text check marks pages (the behavior before 0.2.2).
    /// </summary>
    None = 0,

    /// <summary>
    /// Mark pages that place a raster image covering at least <see cref="AsposePdfGraphicsOptions.MinImageAreaRatio"/> of the page.
    /// </summary>
    RasterImages = 1,

    /// <summary>
    /// Mark pages whose vector paths look like a chart or diagram rather than rules, borders, or table grids.
    /// </summary>
    VectorGraphics = 2,

    /// <summary>
    /// Inspect both raster images and vector paths.
    /// </summary>
    All = RasterImages | VectorGraphics,
}

/// <summary>
/// Thresholds for detecting PDF pages that combine extractable text with raster images or vector graphics,
/// so that those pages are also sent to the vision pipeline through <see cref="DocumentSection.PageImageProvider"/>.
/// </summary>
/// <remarks>
/// Detection is a geometric heuristic, not a classifier: a matched page "may need visual understanding";
/// it is not proven to contain a chart. Coordinates and lengths are PDF points (1/72 inch); area ratios are
/// fractions of the page area.
/// </remarks>
public sealed class AsposePdfGraphicsOptions
{
    /// <summary>
    /// Gets or sets which graphics are inspected. Defaults to <see cref="AsposePdfGraphicsDetection.None"/>,
    /// which keeps the earlier behavior and adds no inspection cost.
    /// </summary>
    public AsposePdfGraphicsDetection Mode { get; set; } = AsposePdfGraphicsDetection.None;

    /// <summary>
    /// Gets or sets the minimum on-page area of a single placed raster image, as a fraction of the page area,
    /// for the page to be a candidate. Smaller images (logos, icons, bullets) are ignored. Defaults to <c>0.05</c>.
    /// </summary>
    public double MinImageAreaRatio { get; set; } = 0.05;

    /// <summary>
    /// Gets or sets the area fraction at or above which a raster image on a page that already has enough text is
    /// treated as a page background (letterhead, OCR scan underlay) and ignored. Defaults to <c>0.9</c>;
    /// set it above <c>1</c> to count such images.
    /// </summary>
    public double BackgroundImageAreaRatio { get; set; } = 0.9;

    /// <summary>
    /// Gets or sets the thickness in points at or below which a path's bounding box counts as a line
    /// (rules, underlines, axes, grid lines, table borders drawn as thin rectangles) and is ignored. Defaults to <c>3</c>.
    /// </summary>
    public double LineMaxThickness { get; set; } = 3.0;

    /// <summary>
    /// Gets or sets the minimum number of curve and diagonal line segments, summed over the page's
    /// non-line paths, for the page to be a candidate (pie slices, line series, diagram connectors). Defaults to <c>5</c>,
    /// so that a six-point line series counts while a single circle or rounded box (four curves) does not.
    /// </summary>
    public int MinComplexSegments { get; set; } = 5;

    /// <summary>
    /// Gets or sets the minimum number of filled axis-aligned shapes that share a baseline (same bottom or same
    /// left edge) and have at least this many distinct lengths, for the page to be a candidate (bar charts).
    /// Uniform shading such as table header cells or zebra rows does not vary in length and is ignored. Defaults to <c>3</c>.
    /// </summary>
    public int MinBarShapes { get; set; } = 3;

    /// <summary>
    /// Gets or sets the minimum combined bounding-box area, as a fraction of the page area, of the paths that
    /// satisfied <see cref="MinComplexSegments"/> or <see cref="MinBarShapes"/>. Small vector icons are ignored. Defaults to <c>0.02</c>.
    /// </summary>
    public double MinVectorAreaRatio { get; set; } = 0.02;

    /// <summary>
    /// Gets or sets the number of vector elements after which inspection stops and the page is marked as a
    /// candidate (dense drawings such as maps, plans, or outlined text). Defaults to <c>20000</c>.
    /// </summary>
    public int MaxVectorElements { get; set; } = 20_000;

    /// <summary>
    /// Gets or sets the vision task requested for pages marked because of graphics (scanned pages keep
    /// <see cref="VisionTaskType.PdfPageToMarkdown"/>). Defaults to <see cref="VisionTaskType.PdfPageToMarkdown"/>,
    /// which transcribes the whole page and annotates figures; <see cref="VisionTaskType.ChartSummary"/> focuses on charts.
    /// </summary>
    public VisionTaskType MixedPageVisionTaskType { get; set; } = VisionTaskType.PdfPageToMarkdown;

    internal void Validate()
    {
        RequireRatio(MinImageAreaRatio, nameof(MinImageAreaRatio));
        RequireRatio(MinVectorAreaRatio, nameof(MinVectorAreaRatio));
        if (double.IsNaN(BackgroundImageAreaRatio) || BackgroundImageAreaRatio <= 0)
        {
            throw new InvalidOperationException($"{nameof(AsposePdfGraphicsOptions)}.{nameof(BackgroundImageAreaRatio)} must be greater than 0.");
        }

        if (double.IsNaN(LineMaxThickness) || LineMaxThickness < 0)
        {
            throw new InvalidOperationException($"{nameof(AsposePdfGraphicsOptions)}.{nameof(LineMaxThickness)} must not be negative.");
        }

        if (MinComplexSegments < 1 || MinBarShapes < 2 || MaxVectorElements < 1)
        {
            throw new InvalidOperationException(
                $"{nameof(AsposePdfGraphicsOptions)} requires {nameof(MinComplexSegments)} >= 1, {nameof(MinBarShapes)} >= 2 and {nameof(MaxVectorElements)} >= 1.");
        }

        if (!Enum.IsDefined(MixedPageVisionTaskType))
        {
            throw new InvalidOperationException($"{nameof(AsposePdfGraphicsOptions)}.{nameof(MixedPageVisionTaskType)} is not a defined {nameof(VisionTaskType)}.");
        }
    }

    private static void RequireRatio(double value, string name)
    {
        if (double.IsNaN(value) || value < 0 || value > 1)
        {
            throw new InvalidOperationException($"{nameof(AsposePdfGraphicsOptions)}.{name} must be between 0 and 1.");
        }
    }
}
