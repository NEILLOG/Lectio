using System.Globalization;
using Aspose.Slides;
using Aspose.Slides.Charts;
using Aspose.Slides.SmartArt;
using Lectio.Abstractions;
using Lectio.Parsers.Aspose.Internal;
using SlidesLoadOptions = Aspose.Slides.LoadOptions;

namespace Lectio.Parsers.Aspose;

/// <summary>
/// Enterprise presentation parser powered by <c>Aspose.Slides.NET6.CrossPlatform</c> supporting <c>.ppt</c>
/// and <c>.pptx</c> with dual-track text/table/speaker-notes extraction and deferred cross-platform
/// slide-to-PNG rendering.
/// </summary>
public sealed class AsposePowerPointParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".ppt", ".pptx"];

    private static readonly ParserCapabilities ParserCaps = new()
    {
        SupportsPageRendering = true,
        SupportsChartRendering = true,
        SupportsLegacyFormats = true,
        SupportsFormulaCalculation = false,
    };

    private readonly AsposeParserOptions _options;
    private readonly AsposeLicenseBootstrapper _licenseBootstrapper;

    /// <summary>
    /// Initializes a new instance of <see cref="AsposePowerPointParser"/>.
    /// </summary>
    /// <param name="options">Optional parser configuration controlling size limits, priority, and slide render scale.</param>
    /// <param name="licenseBootstrapper">Optional shared license and font bootstrapper.</param>
    public AsposePowerPointParser(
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

        using Presentation presentation = LoadPresentation(rawBytes, request.FileName, request.Password);
        float renderScale = _options.SlideRenderScale > 0.0f ? _options.SlideRenderScale : 2.0f;

        var sections = new List<DocumentSection>(presentation.Slides.Count);
        for (int slideIndex = 0; slideIndex < presentation.Slides.Count; slideIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ISlide slide = presentation.Slides[slideIndex];
            DocumentSection section = ExtractSlideSection(
                slide,
                slideIndex,
                rawBytes,
                request.Password,
                renderScale);
            sections.Add(section);
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("title", presentation.DocumentProperties.Title ?? string.Empty),
                new KeyValuePair<string, string>("author", presentation.DocumentProperties.Author ?? string.Empty),
                new KeyValuePair<string, string>("slideCount", presentation.Slides.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = MetadataHelper.GetNormalizedExtension(request.FileName),
            DocumentKind = DocumentKind.PowerPoint,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(AsposePowerPointParser),
        };
    }

    private DocumentSection ExtractSlideSection(
        ISlide slide,
        int slideIndex,
        byte[] rawBytes,
        string? password,
        float renderScale)
    {
        var blocks = new List<DocumentBlock>();
        string? slideTitle = null;
        bool hasVisualContent = false;

        ExtractShapes(slide.Shapes, blocks, ref slideTitle, ref hasVisualContent);

        string? speakerNotes = ExtractSpeakerNotes(slide);
        int slideNumber = slide.SlideNumber > 0 ? slide.SlideNumber : slideIndex + 1;
        int capturedSlideIndex = slideIndex;

        return new DocumentSection
        {
            Title = slideTitle,
            HeadingPath = slideTitle is null ? [] : [slideTitle],
            SlideNumber = slideNumber,
            Blocks = blocks,
            SpeakerNotes = speakerNotes,
            NeedsVisionFallback = hasVisualContent,
            VisionTaskType = VisionTaskType.SlideDiagramDescribe,
            PageImageMimeType = "image/png",
            PageImageProvider = ct => RenderSlidePngAsync(
                rawBytes,
                password,
                capturedSlideIndex,
                renderScale,
                ct),
        };
    }

    private void ExtractShapes(
        IShapeCollection shapes,
        List<DocumentBlock> blocks,
        ref string? slideTitle,
        ref bool hasVisualContent)
    {
        foreach (IShape shape in shapes)
        {
            if (shape.Hidden)
            {
                continue;
            }

            switch (shape)
            {
                case IGroupShape groupShape:
                    hasVisualContent = true;
                    ExtractShapes(groupShape.Shapes, blocks, ref slideTitle, ref hasVisualContent);
                    break;

                case ITable table:
                    TableBlock? tableBlock = ExtractTableBlock(table);
                    if (tableBlock is not null)
                    {
                        blocks.Add(tableBlock);
                    }

                    break;

                case IPictureFrame:
                case IChart:
                case IConnector:
                case IOleObjectFrame:
                    hasVisualContent = true;
                    break;

                case ISmartArt smartArt:
                    hasVisualContent = true;
                    ExtractSmartArtText(smartArt, blocks);
                    break;

                case IAutoShape autoShape:
                    if (IsVisualDiagramAutoShape(autoShape))
                    {
                        hasVisualContent = true;
                    }

                    ExtractAutoShapeText(autoShape, blocks, ref slideTitle);
                    break;
            }
        }
    }

    private void ExtractAutoShapeText(
        IAutoShape autoShape,
        List<DocumentBlock> blocks,
        ref string? slideTitle)
    {
        ITextFrame? textFrame = autoShape.TextFrame;
        if (textFrame is null)
        {
            return;
        }

        if (_options.FilterEvaluationWatermark && IsAsposeEvaluationWatermarkTextFrame(textFrame))
        {
            return;
        }

        bool isTitlePlaceholder = autoShape.Placeholder?.Type is
            PlaceholderType.Title or
            PlaceholderType.CenteredTitle;

        if (isTitlePlaceholder)
        {
            string titleText = NormalizeText(textFrame.Text);
            if (!string.IsNullOrWhiteSpace(titleText))
            {
                slideTitle ??= titleText;
                blocks.Add(new HeadingBlock(1, titleText));
            }

            return;
        }

        foreach (IParagraph paragraph in textFrame.Paragraphs)
        {
            string text = NormalizeText(paragraph.Text);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            BulletType bulletType = paragraph.ParagraphFormat.Bullet.Type;
            bool isListItem = bulletType is BulletType.Symbol or BulletType.Numbered or BulletType.Picture;
            blocks.Add(new ParagraphBlock(text, isListItem));
        }
    }

    private void ExtractSmartArtText(ISmartArt smartArt, List<DocumentBlock> blocks)
    {
        foreach (ISmartArtNode node in smartArt.AllNodes)
        {
            if (node.IsHidden)
            {
                continue;
            }

            string? text = node.TextFrame?.Text;
            string normalized = NormalizeText(text);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                blocks.Add(new ParagraphBlock(normalized, isListItem: true));
            }
        }
    }

    private TableBlock? ExtractTableBlock(ITable table)
    {
        int rowCount = table.Rows.Count;
        int colCount = table.Columns.Count;
        if (rowCount == 0 || colCount == 0)
        {
            return null;
        }

        var grid = new TableCellEntry?[rowCount][];
        for (int r = 0; r < rowCount; r++)
        {
            grid[r] = new TableCellEntry?[colCount];
            IRow row = table.Rows[r];

            for (int c = 0; c < colCount && c < row.Count; c++)
            {
                ICell cell = row[c];
                if (cell.FirstRowIndex != r || cell.FirstColumnIndex != c)
                {
                    continue;
                }

                string text = NormalizeText(cell.TextFrame?.Text);
                int rowSpan = Math.Max(1, cell.RowSpan);
                int colSpan = Math.Max(1, cell.ColSpan);
                grid[r][c] = new TableCellEntry(text, rowSpan, colSpan);
            }
        }

        return TableFormatHelper.BuildTableBlock(
            grid,
            sheetName: null,
            baseOneBasedRowIndex: 1,
            explicitHeaderRowCount: 0,
            caption: null);
    }

    private string? ExtractSpeakerNotes(ISlide slide)
    {
        string? rawNotes = slide.NotesSlideManager.NotesSlide?.NotesTextFrame?.Text;
        string cleaned = NormalizeText(rawNotes);
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private string NormalizeText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        string normalized = rawText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace('\v', '\n')
            .Trim();

        if (_options.FilterEvaluationWatermark)
        {
            if (EvaluationWatermarkHelper.IsPureEvaluationWatermarkText(normalized))
            {
                return string.Empty;
            }

            normalized = EvaluationWatermarkHelper.StripEvaluationWatermarkLines(normalized);
        }

        return normalized;
    }

    private static bool IsAsposeEvaluationWatermarkTextFrame(ITextFrame textFrame)
    {
        if (EvaluationWatermarkHelper.IsPureEvaluationWatermarkText(textFrame.Text))
        {
            return true;
        }

        if (textFrame.Paragraphs.Count < 3)
        {
            return false;
        }

        const string truncationSuffix = "text has been truncated due to evaluation version limitation.";
        string p0 = textFrame.Paragraphs[0].Text?.Trim() ?? string.Empty;
        string p1 = textFrame.Paragraphs[1].Text?.Trim() ?? string.Empty;
        string p2 = textFrame.Paragraphs[2].Text?.Trim() ?? string.Empty;

        return p0.StartsWith("Evalu", StringComparison.OrdinalIgnoreCase) &&
               p0.Contains(truncationSuffix, StringComparison.OrdinalIgnoreCase) &&
               p1.StartsWith("Creat", StringComparison.OrdinalIgnoreCase) &&
               p1.Contains(truncationSuffix, StringComparison.OrdinalIgnoreCase) &&
               p2.StartsWith("Copyr", StringComparison.OrdinalIgnoreCase) &&
               p2.Contains(truncationSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVisualDiagramAutoShape(IAutoShape autoShape)
    {
        if (autoShape.Placeholder is not null)
        {
            return autoShape.Placeholder.Type is
                PlaceholderType.Chart or
                PlaceholderType.Diagram or
                PlaceholderType.ClipArt or
                PlaceholderType.Picture or
                PlaceholderType.Media or
                PlaceholderType.Object;
        }

        if (autoShape.TextFrame is null)
        {
            return true;
        }

        return !autoShape.IsTextBox &&
               autoShape.ShapeType is not (ShapeType.Rectangle or ShapeType.NotDefined);
    }

    private static Presentation LoadPresentation(byte[] rawBytes, string fileName, string? password)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            var loadOptions = new SlidesLoadOptions();
            if (!string.IsNullOrEmpty(password))
            {
                loadOptions.Password = password;
            }

            return new Presentation(ms, loadOptions);
        }
        catch (InvalidPasswordException ex)
        {
            throw new InvalidOperationException(
                $"Failed to open password-protected presentation '{fileName}': invalid or missing password.",
                ex);
        }
        catch (PptException ex)
        {
            throw new InvalidOperationException(
                $"Failed to parse presentation '{fileName}': {ex.Message}",
                ex);
        }
    }

    private static ValueTask<ReadOnlyMemory<byte>> RenderSlidePngAsync(
        byte[] rawBytes,
        string? password,
        int slideIndex,
        float scale,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using Presentation presentation = LoadPresentation(rawBytes, "slide-render", password);
        if (slideIndex < 0 || slideIndex >= presentation.Slides.Count)
        {
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        using IImage image = presentation.Slides[slideIndex].GetImage(scale, scale);
        using var outMs = new MemoryStream();
        image.Save(outMs, ImageFormat.Png);
        return ValueTask.FromResult<ReadOnlyMemory<byte>>(outMs.ToArray());
    }
}
