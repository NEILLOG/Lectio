using Aspose.Pdf;
using Aspose.Pdf.Operators;
using Aspose.Pdf.Vector;
using PdfPoint = Aspose.Pdf.Point;
using PdfRectangle = Aspose.Pdf.Rectangle;

namespace Lectio.Parsers.Aspose.Internal;

/// <summary>Why a PDF page was marked as a vision candidate; serialized into document metadata.</summary>
[Flags]
internal enum PdfVisionCandidateReasons
{
    None = 0,
    LowText = 1,
    RasterImage = 2,
    VectorPaths = 4,
    VectorBars = 8,
    VectorDense = 16,
}

/// <summary>
/// Geometric inspection of a PDF page's placed images and vector paths. It reports what looks like a figure;
/// it never claims that the page contains a chart.
/// </summary>
internal static class PdfGraphicsInspector
{
    private const double DiagonalTolerance = 1.0; // points; smaller offsets are treated as axis-aligned
    private const double GroupingTolerance = 1.0; // points; rounding for shared baselines and distinct lengths
    private const int MaxFormDepth = 8;

    public static PdfVisionCandidateReasons InspectRasterImages(
        Page page,
        PdfRectangle pageRect,
        bool pageHasEnoughText,
        AsposePdfGraphicsOptions options,
        CancellationToken cancellationToken)
    {
        double pageArea = Area(pageRect);
        var absorber = new ImagePlacementAbsorber { IsReadOnlyMode = true };
        absorber.Visit(page);

        foreach (ImagePlacement placement in absorber.ImagePlacements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double ratio = ClippedArea(placement.Rectangle, pageRect) / pageArea;
            if (pageHasEnoughText && ratio >= options.BackgroundImageAreaRatio)
            {
                continue;
            }

            if (ratio >= options.MinImageAreaRatio && ratio > 0)
            {
                return PdfVisionCandidateReasons.RasterImage;
            }
        }

        return PdfVisionCandidateReasons.None;
    }

    public static PdfVisionCandidateReasons InspectVectorGraphics(
        Page page,
        PdfRectangle pageRect,
        AsposePdfGraphicsOptions options,
        CancellationToken cancellationToken)
    {
        using var absorber = new GraphicsAbsorber();
        absorber.Visit(page);

        var paths = new List<GraphicElement>();
        if (!Collect(absorber.Elements, paths, 0, options.MaxVectorElements, cancellationToken))
        {
            return PdfVisionCandidateReasons.VectorDense;
        }

        double pageArea = Area(pageRect);
        var complexShapes = new Dictionary<(long, long, long, long), int>();
        var filledShapes = new HashSet<(long X, long Y, long W, long H)>();

        foreach (GraphicElement path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PathShape shape = Analyze(path.Operators);
            if (!shape.Painted)
            {
                continue; // clipping paths and other unpainted geometry
            }

            PdfRectangle r = path.Rectangle;
            double width = Math.Abs(r.URX - r.LLX);
            double height = Math.Abs(r.URY - r.LLY);
            if (Math.Min(width, height) <= options.LineMaxThickness)
            {
                continue; // rules, axes, underlines, borders drawn as thin boxes
            }

            var key = (Round(Math.Min(r.LLX, r.URX)), Round(Math.Min(r.LLY, r.URY)), Round(width), Round(height));
            if (shape.ComplexSegments > 0)
            {
                // A fill and a stroke of the same outline are absorbed as two paths; count the outline once.
                complexShapes[key] = Math.Max(complexShapes.GetValueOrDefault(key), shape.ComplexSegments);
            }
            else if (shape.Filled)
            {
                filledShapes.Add(key);
            }

            // Stroke-only axis-aligned outlines are frames and table cells, not figures.
        }

        PdfVisionCandidateReasons reasons = PdfVisionCandidateReasons.None;

        int complexSegments = complexShapes.Values.Sum();
        double complexArea = complexShapes.Keys.Sum(static k => (double)k.Item3 * k.Item4);
        if (complexSegments >= options.MinComplexSegments &&
            complexArea / pageArea >= options.MinVectorAreaRatio)
        {
            reasons |= PdfVisionCandidateReasons.VectorPaths;
        }

        double barArea = Math.Max(
            BarGroupArea(filledShapes, static s => s.Y, static s => s.H, options.MinBarShapes),
            BarGroupArea(filledShapes, static s => s.X, static s => s.W, options.MinBarShapes));
        if (barArea > 0 && barArea / pageArea >= options.MinVectorAreaRatio)
        {
            reasons |= PdfVisionCandidateReasons.VectorBars;
        }

        return reasons;
    }

    public static string Describe(PdfVisionCandidateReasons reasons)
    {
        var parts = new List<string>(4);
        if (reasons.HasFlag(PdfVisionCandidateReasons.LowText))
        {
            parts.Add("low-text");
        }

        if (reasons.HasFlag(PdfVisionCandidateReasons.RasterImage))
        {
            parts.Add("raster-image");
        }

        if (reasons.HasFlag(PdfVisionCandidateReasons.VectorPaths))
        {
            parts.Add("vector-paths");
        }

        if (reasons.HasFlag(PdfVisionCandidateReasons.VectorBars))
        {
            parts.Add("vector-bars");
        }

        if (reasons.HasFlag(PdfVisionCandidateReasons.VectorDense))
        {
            parts.Add("vector-dense");
        }

        return string.Join('+', parts);
    }

    private static bool Collect(
        GraphicElementCollection elements,
        List<GraphicElement> paths,
        int depth,
        int maxElements,
        CancellationToken cancellationToken)
    {
        foreach (GraphicElement element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element is XFormPlacement form)
            {
                if (depth < MaxFormDepth && !Collect(form.Elements, paths, depth + 1, maxElements, cancellationToken))
                {
                    return false;
                }

                continue;
            }

            paths.Add(element);
            if (paths.Count > maxElements)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Sum of shape areas in the largest group of filled shapes that share a baseline and whose lengths along the
    /// other axis take at least <paramref name="minShapes"/> distinct values (vertical or horizontal bars).
    /// </summary>
    private static double BarGroupArea(
        HashSet<(long X, long Y, long W, long H)> shapes,
        Func<(long X, long Y, long W, long H), long> baseline,
        Func<(long X, long Y, long W, long H), long> length,
        int minShapes)
    {
        double best = 0;
        foreach (IGrouping<long, (long X, long Y, long W, long H)> group in shapes.GroupBy(baseline))
        {
            if (group.Select(length).Distinct().Count() >= minShapes)
            {
                best = Math.Max(best, group.Sum(static s => (double)s.W * s.H));
            }
        }

        return best;
    }

    private static PathShape Analyze(List<Operator> operators)
    {
        bool painted = false;
        bool filled = false;
        int complex = 0;
        PdfPoint? current = null;
        PdfPoint? start = null;

        foreach (Operator op in operators)
        {
            switch (op)
            {
                case MoveTo move:
                    current = start = new PdfPoint(move.X, move.Y);
                    break;
                case LineTo line:
                    if (current is { } from &&
                        Math.Abs(line.X - from.X) > DiagonalTolerance &&
                        Math.Abs(line.Y - from.Y) > DiagonalTolerance)
                    {
                        complex++;
                    }

                    current = new PdfPoint(line.X, line.Y);
                    break;
                case CurveTo1 curve1:
                    complex++;
                    current = LastPoint(curve1.Points);
                    break;
                case CurveTo2 curve2:
                    complex++;
                    current = LastPoint(curve2.Points);
                    break;
                case CurveTo:
                    complex++;
                    current = null; // end point is not exposed
                    break;
                case Re:
                    current = start = null;
                    break;
                case ClosePath:
                    current = start;
                    break;
                case Fill or EOFill or ObsoleteFill:
                    painted = filled = true;
                    break;
                case FillStroke or EOFillStroke or ClosePathFillStroke or ClosePathEOFillStroke:
                    painted = filled = true;
                    current = start;
                    break;
                case Stroke:
                    painted = true;
                    break;
                case ClosePathStroke:
                    painted = true;
                    current = start;
                    break;
            }
        }

        return new PathShape(painted, filled, complex);
    }

    private static PdfPoint? LastPoint(PdfPoint[]? points) =>
        points is { Length: > 0 } ? points[^1] : null;

    private static long Round(double value) => (long)Math.Round(value / GroupingTolerance);

    private static double Area(PdfRectangle r) =>
        Math.Max(1.0, Math.Abs(r.URX - r.LLX) * Math.Abs(r.URY - r.LLY));

    private static double ClippedArea(PdfRectangle r, PdfRectangle page)
    {
        double width = Math.Min(Math.Max(r.LLX, r.URX), page.URX) - Math.Max(Math.Min(r.LLX, r.URX), page.LLX);
        double height = Math.Min(Math.Max(r.LLY, r.URY), page.URY) - Math.Max(Math.Min(r.LLY, r.URY), page.LLY);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private readonly record struct PathShape(bool Painted, bool Filled, int ComplexSegments);
}
