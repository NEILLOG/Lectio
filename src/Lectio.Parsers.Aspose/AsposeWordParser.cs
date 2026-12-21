using System.Globalization;
using System.Text;
using Aspose.Words;
using Aspose.Words.Drawing;
using Aspose.Words.Fields;
using Aspose.Words.Rendering;
using Aspose.Words.Saving;
using Aspose.Words.Tables;
using Lectio.Abstractions;
using Lectio.Parsers.Aspose.Internal;
using WordLoadOptions = Aspose.Words.Loading.LoadOptions;

namespace Lectio.Parsers.Aspose;

/// <summary>
/// Enterprise Word document parser powered by <c>Aspose.Words</c> supporting legacy and modern formats
/// (<c>.doc</c>, <c>.docx</c>, <c>.rtf</c>) with heading hierarchy, list items, merged-cell HTML tables,
/// embedded images, and password-protected documents.
/// </summary>
public sealed class AsposeWordParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".doc", ".docx", ".rtf"];

    private static readonly ParserCapabilities ParserCaps = new()
    {
        SupportsPageRendering = false,
        SupportsChartRendering = true,
        SupportsLegacyFormats = true,
        SupportsFormulaCalculation = false,
    };

    private readonly AsposeParserOptions _options;
    private readonly AsposeLicenseBootstrapper _licenseBootstrapper;

    /// <summary>
    /// Initializes a new instance of <see cref="AsposeWordParser"/>.
    /// </summary>
    /// <param name="options">Optional parser configuration controlling size limits, priority, and watermark filtering.</param>
    /// <param name="licenseBootstrapper">Optional shared license and font bootstrapper.</param>
    public AsposeWordParser(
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

        Document document = LoadDocument(rawBytes, request.FileName, request.Password);
        document.UpdateListLabels();

        var shapeIndices = BuildShapeIndexLookup(document);
        var visitor = new WordDocumentVisitor(
            rawBytes,
            request.Password,
            shapeIndices,
            _options.IncludeWordHeadersAndFooters,
            _options.FilterEvaluationWatermark);

        document.Accept(visitor);
        IReadOnlyList<DocumentSection> sections = visitor.BuildSections();

        var warnings = new List<string>();
        EvaluationWatermarkHelper.AppendInitializationWarnings(_licenseBootstrapper, warnings);

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("title", document.BuiltInDocumentProperties.Title ?? string.Empty),
                new KeyValuePair<string, string>("author", document.BuiltInDocumentProperties.Author ?? string.Empty),
                new KeyValuePair<string, string>("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = MetadataHelper.GetNormalizedExtension(request.FileName),
            DocumentKind = DocumentKind.Word,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(AsposeWordParser),
        };
    }

    private static Document LoadDocument(byte[] rawBytes, string fileName, string? password)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);

            // Aspose.Words silently loads arbitrary bytes as plain text, which would index garbage for a binary format.
            FileFormatInfo detected = FileFormatUtil.DetectFileFormat(ms);
            if (detected.LoadFormat is LoadFormat.Unknown or LoadFormat.Text)
            {
                throw ParseFailures.Corrupted("Word");
            }

            ms.Position = 0;
            var loadOptions = new WordLoadOptions();
            if (!string.IsNullOrEmpty(password))
            {
                loadOptions.Password = password;
            }

            return new Document(ms, loadOptions);
        }
        catch (IncorrectPasswordException ex)
        {
            throw ParseFailures.PasswordProtected("Word", !string.IsNullOrEmpty(password), ex);
        }
        catch (Exception ex) when (ParseFailures.IsLoadFailure(ex))
        {
            throw ParseFailures.Corrupted("Word", ex);
        }
    }

    private static Dictionary<Shape, int> BuildShapeIndexLookup(Document document)
    {
        NodeCollection shapes = document.GetChildNodes(NodeType.Shape, true);
        var lookup = new Dictionary<Shape, int>(shapes.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < shapes.Count; i++)
        {
            if (shapes[i] is Shape shape)
            {
                lookup[shape] = i;
            }
        }

        return lookup;
    }

    private static ValueTask<ReadOnlyMemory<byte>> RenderShapeBytesAsync(
        byte[] rawBytes,
        string? password,
        int shapeIndex,
        bool renderAsPng,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Document doc = LoadDocument(rawBytes, "embedded-shape", password);
        NodeCollection shapes = doc.GetChildNodes(NodeType.Shape, true);
        if (shapeIndex < 0 || shapeIndex >= shapes.Count || shapes[shapeIndex] is not Shape shape)
        {
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        if (!renderAsPng && shape.HasImage && shape.ImageData is { HasImage: true } imageData)
        {
            byte[] imageBytes = imageData.ToByteArray();
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(imageBytes);
        }

        using var outMs = new MemoryStream();
        var renderer = new ShapeRenderer(shape);
        var saveOptions = new ImageSaveOptions(SaveFormat.Png)
        {
            Resolution = 200,
        };
        renderer.Save(outMs, saveOptions);
        return ValueTask.FromResult<ReadOnlyMemory<byte>>(outMs.ToArray());
    }

    private sealed class WordDocumentVisitor : DocumentVisitor
    {
        private readonly byte[] _rawBytes;
        private readonly string? _password;
        private readonly Dictionary<Shape, int> _shapeIndices;
        private readonly bool _includeHeadersAndFooters;
        private readonly bool _filterEvaluationWatermark;

        private readonly List<DocumentSection> _sections = [];
        private readonly List<(int Level, string Text)> _headingStack = [];
        private List<DocumentBlock> _currentBlocks = [];
        private string? _currentTitle;
        private IReadOnlyList<string> _currentHeadingPath = [];

        public WordDocumentVisitor(
            byte[] rawBytes,
            string? password,
            Dictionary<Shape, int> shapeIndices,
            bool includeHeadersAndFooters,
            bool filterEvaluationWatermark)
        {
            _rawBytes = rawBytes;
            _password = password;
            _shapeIndices = shapeIndices;
            _includeHeadersAndFooters = includeHeadersAndFooters;
            _filterEvaluationWatermark = filterEvaluationWatermark;
        }

        public IReadOnlyList<DocumentSection> BuildSections()
        {
            FlushCurrentSection();
            return _sections;
        }

        public override VisitorAction VisitHeaderFooterStart(HeaderFooter headerFooter)
        {
            return _includeHeadersAndFooters ? VisitorAction.Continue : VisitorAction.SkipThisNode;
        }

        public override VisitorAction VisitCommentStart(Comment comment)
        {
            return VisitorAction.SkipThisNode;
        }

        public override VisitorAction VisitParagraphStart(Paragraph paragraph)
        {
            string rawText = ExtractInlineParagraphText(paragraph);
            if (_filterEvaluationWatermark)
            {
                if (EvaluationWatermarkHelper.IsPureEvaluationWatermarkText(rawText))
                {
                    return VisitorAction.Continue;
                }

                rawText = EvaluationWatermarkHelper.StripEvaluationWatermarkLines(rawText);
            }

            if (string.IsNullOrWhiteSpace(rawText))
            {
                return VisitorAction.Continue;
            }

            int? headingLevel = ResolveHeadingLevel(paragraph);
            if (headingLevel is { } level)
            {
                FlushCurrentSection();
                UpdateHeadingStack(level, rawText);
                _currentTitle = rawText;
                _currentHeadingPath = _headingStack.Select(static h => h.Text).ToArray();
                _currentBlocks = [new HeadingBlock(level, rawText)];
                return VisitorAction.Continue;
            }

            if (paragraph.IsListItem)
            {
                string listText = FormatListItemText(paragraph, rawText);
                _currentBlocks.Add(new ParagraphBlock(listText, isListItem: true));
            }
            else
            {
                _currentBlocks.Add(new ParagraphBlock(rawText, isListItem: false));
            }

            return VisitorAction.Continue;
        }

        public override VisitorAction VisitTableStart(Table table)
        {
            TableBlock? tableBlock = ExtractTableBlock(table);
            if (tableBlock is not null)
            {
                _currentBlocks.Add(tableBlock);
            }

            foreach (Node node in table.GetChildNodes(NodeType.Shape, true))
            {
                if (node is Shape shape && (shape.HasChart || (shape.HasImage && shape.ImageData is { HasImage: true })))
                {
                    ImageBlock? imageBlock = CreateImageBlock(shape);
                    if (imageBlock is not null)
                    {
                        _currentBlocks.Add(imageBlock);
                    }
                }
            }

            return VisitorAction.SkipThisNode;
        }

        public override VisitorAction VisitShapeStart(Shape shape)
        {
            ImageBlock? imageBlock = CreateImageBlock(shape);
            if (imageBlock is not null)
            {
                _currentBlocks.Add(imageBlock);
                return VisitorAction.SkipThisNode;
            }

            return VisitorAction.Continue;
        }

        private ImageBlock? CreateImageBlock(Shape shape)
        {
            if (!_shapeIndices.TryGetValue(shape, out int shapeIndex))
            {
                return null;
            }

            if (shape.HasChart)
            {
                string? caption = ResolveShapeCaption(shape);
                string? altText = string.IsNullOrWhiteSpace(shape.AlternativeText)
                    ? null
                    : shape.AlternativeText.Trim();

                return new ImageBlock
                {
                    MimeType = "image/png",
                    Caption = caption,
                    AltText = altText,
                    RequiresVisionAnalysis = true,
                    VisionTaskType = VisionTaskType.ChartSummary,
                    ImageBytesProvider = ct => RenderShapeBytesAsync(_rawBytes, _password, shapeIndex, renderAsPng: true, ct),
                };
            }

            if (!shape.HasImage || shape.ImageData is not { HasImage: true } imageData)
            {
                return null;
            }

            (string mimeType, bool renderAsPng) = ResolveImageMimeType(imageData.ImageType);
            return new ImageBlock
            {
                MimeType = mimeType,
                Caption = ResolveShapeCaption(shape),
                AltText = string.IsNullOrWhiteSpace(shape.AlternativeText) ? null : shape.AlternativeText.Trim(),
                RequiresVisionAnalysis = true,
                VisionTaskType = VisionTaskType.GeneralImageOcr,
                ImageBytesProvider = ct => RenderShapeBytesAsync(_rawBytes, _password, shapeIndex, renderAsPng, ct),
            };
        }

        private TableBlock? ExtractTableBlock(Table table)
        {
            table.ConvertToHorizontallyMergedCells();

            int rowCount = table.Rows.Count;
            if (rowCount == 0)
            {
                return null;
            }

            int maxCols = 0;
            foreach (Row row in table.Rows)
            {
                if (row.Cells.Count > maxCols)
                {
                    maxCols = row.Cells.Count;
                }
            }

            if (maxCols == 0)
            {
                return null;
            }

            var grid = new TableCellEntry?[rowCount][];
            var anchors = new (int Row, int Col)[rowCount, maxCols];
            for (int r = 0; r < rowCount; r++)
            {
                grid[r] = new TableCellEntry?[maxCols];
            }

            int explicitHeaderRows = 0;
            bool stillInHeaderRows = true;

            for (int r = 0; r < rowCount; r++)
            {
                Row row = table.Rows[r];
                if (stillInHeaderRows && row.RowFormat.HeadingFormat)
                {
                    explicitHeaderRows++;
                }
                else
                {
                    stillInHeaderRows = false;
                }

                for (int c = 0; c < row.Cells.Count; c++)
                {
                    Cell cell = row.Cells[c];
                    bool hPrev = cell.CellFormat.HorizontalMerge == CellMerge.Previous && c > 0;
                    bool vPrev = cell.CellFormat.VerticalMerge == CellMerge.Previous && r > 0;

                    if (!hPrev && !vPrev)
                    {
                        anchors[r, c] = (r, c);
                        string cellText = ExtractCellText(cell);
                        grid[r][c] = new TableCellEntry(cellText, 1, 1);
                    }
                    else if (hPrev && !vPrev)
                    {
                        (int ar, int ac) = anchors[r, c - 1];
                        anchors[r, c] = (ar, ac);
                        if (ar == r && grid[ar][ac] is { } origin)
                        {
                            grid[ar][ac] = origin with { ColSpan = origin.ColSpan + 1 };
                        }
                    }
                    else if (!hPrev && vPrev)
                    {
                        (int ar, int ac) = anchors[r - 1, c];
                        anchors[r, c] = (ar, ac);
                        if (ac == c && grid[ar][ac] is { } origin)
                        {
                            grid[ar][ac] = origin with { RowSpan = origin.RowSpan + 1 };
                        }
                    }
                    else
                    {
                        anchors[r, c] = anchors[r - 1, c];
                    }
                }
            }

            string? caption = string.IsNullOrWhiteSpace(table.Title) ? null : table.Title.Trim();
            return TableFormatHelper.BuildTableBlock(
                grid,
                sheetName: null,
                baseOneBasedRowIndex: 1,
                explicitHeaderRowCount: explicitHeaderRows,
                caption: caption);
        }

        private string ExtractCellText(Cell cell)
        {
            var paragraphs = new List<string>();
            foreach (Paragraph paragraph in cell.Paragraphs)
            {
                string text = ExtractInlineParagraphText(paragraph);
                if (_filterEvaluationWatermark)
                {
                    text = EvaluationWatermarkHelper.StripEvaluationWatermarkLines(text);
                }

                if (!string.IsNullOrWhiteSpace(text))
                {
                    paragraphs.Add(text);
                }
            }

            return string.Join("\n", paragraphs);
        }

        private static string ExtractInlineParagraphText(Paragraph paragraph)
        {
            var sb = new StringBuilder();
            var fieldCodeStack = new Stack<bool>();

            foreach (Node child in paragraph.GetChildNodes(NodeType.Any, false))
            {
                switch (child)
                {
                    case FieldStart:
                        fieldCodeStack.Push(true);
                        break;

                    case FieldSeparator:
                        if (fieldCodeStack.Count > 0)
                        {
                            fieldCodeStack.Pop();
                            fieldCodeStack.Push(false);
                        }

                        break;

                    case FieldEnd:
                        if (fieldCodeStack.Count > 0)
                        {
                            fieldCodeStack.Pop();
                        }

                        break;

                    case Run run when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendSanitizedText(sb, run.Text);
                        break;

                    case SpecialChar specialChar when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendSanitizedText(sb, specialChar.GetText());
                        break;

                    case BookmarkStart:
                    case BookmarkEnd:
                    case Shape:
                    case GroupShape:
                    case Comment:
                        break;

                    case CompositeNode composite when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendCompositeInlineText(composite, sb, fieldCodeStack);
                        break;
                }
            }

            return sb.ToString().Trim();
        }

        private static void AppendCompositeInlineText(
            CompositeNode composite,
            StringBuilder sb,
            Stack<bool> fieldCodeStack)
        {
            foreach (Node child in composite.GetChildNodes(NodeType.Any, false))
            {
                switch (child)
                {
                    case FieldStart:
                        fieldCodeStack.Push(true);
                        break;

                    case FieldSeparator:
                        if (fieldCodeStack.Count > 0)
                        {
                            fieldCodeStack.Pop();
                            fieldCodeStack.Push(false);
                        }

                        break;

                    case FieldEnd:
                        if (fieldCodeStack.Count > 0)
                        {
                            fieldCodeStack.Pop();
                        }

                        break;

                    case Run run when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendSanitizedText(sb, run.Text);
                        break;

                    case SpecialChar specialChar when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendSanitizedText(sb, specialChar.GetText());
                        break;

                    case Shape:
                    case GroupShape:
                    case Comment:
                        break;

                    case CompositeNode nested when fieldCodeStack.Count == 0 || !fieldCodeStack.Peek():
                        AppendCompositeInlineText(nested, sb, fieldCodeStack);
                        break;
                }
            }
        }

        private static void AppendSanitizedText(StringBuilder sb, string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            foreach (char ch in text)
            {
                switch (ch)
                {
                    case ControlChar.LineBreakChar:
                    case ControlChar.LineFeedChar:
                        sb.Append('\n');
                        break;

                    case ControlChar.TabChar:
                        sb.Append(' ');
                        break;

                    case ControlChar.NonBreakingSpaceChar:
                        sb.Append(' ');
                        break;

                    case ControlChar.CellChar:
                    case ControlChar.ParagraphBreakChar:
                    case ControlChar.PageBreakChar:
                    case ControlChar.ColumnBreakChar:
                    case ControlChar.FieldStartChar:
                    case ControlChar.FieldSeparatorChar:
                    case ControlChar.FieldEndChar:
                        break;

                    default:
                        if (!char.IsControl(ch))
                        {
                            sb.Append(ch);
                        }

                        break;
                }
            }
        }

        private static int? ResolveHeadingLevel(Paragraph paragraph)
        {
            StyleIdentifier styleId = paragraph.ParagraphFormat.StyleIdentifier;
            int? byStyle = styleId switch
            {
                StyleIdentifier.Heading1 => 1,
                StyleIdentifier.Heading2 => 2,
                StyleIdentifier.Heading3 => 3,
                StyleIdentifier.Heading4 => 4,
                StyleIdentifier.Heading5 => 5,
                StyleIdentifier.Heading6 => 6,
                StyleIdentifier.Heading7 or StyleIdentifier.Heading8 or StyleIdentifier.Heading9 => 6,
                _ => null,
            };

            if (byStyle is not null)
            {
                return byStyle;
            }

            if (styleId is >= StyleIdentifier.Toc1 and <= StyleIdentifier.Toc9)
            {
                return null;
            }

            if (paragraph.IsListItem)
            {
                return null;
            }

            return paragraph.ParagraphFormat.OutlineLevel switch
            {
                OutlineLevel.Level1 => 1,
                OutlineLevel.Level2 => 2,
                OutlineLevel.Level3 => 3,
                OutlineLevel.Level4 => 4,
                OutlineLevel.Level5 => 5,
                OutlineLevel.Level6 => 6,
                OutlineLevel.Level7 or OutlineLevel.Level8 or OutlineLevel.Level9 => 6,
                _ => null,
            };
        }

        private static string FormatListItemText(Paragraph paragraph, string rawText)
        {
            string? label = paragraph.ListLabel.LabelString?.Trim();
            if (string.IsNullOrEmpty(label) || IsBulletGlyph(label))
            {
                return $"- {rawText}";
            }

            return $"{label} {rawText}";
        }

        private static bool IsBulletGlyph(string label)
        {
            if (label.Length != 1)
            {
                return false;
            }

            char ch = label[0];
            return ch is '\u2022' or '\u25e6' or '\u25aa' or '\u25cf' or '\u25cb' or 'o' or '-' or '*' ||
                   char.GetUnicodeCategory(ch) == UnicodeCategory.PrivateUse;
        }

        private static string? ResolveShapeCaption(Shape shape)
        {
            if (!string.IsNullOrWhiteSpace(shape.Title))
            {
                return shape.Title.Trim();
            }

            if (!string.IsNullOrWhiteSpace(shape.ImageData?.Title))
            {
                return shape.ImageData.Title.Trim();
            }

            if (shape.HasChart && !string.IsNullOrWhiteSpace(shape.Chart?.Title?.Text))
            {
                return shape.Chart.Title.Text.Trim();
            }

            return null;
        }

        private static (string MimeType, bool RenderAsPng) ResolveImageMimeType(ImageType imageType) =>
            imageType switch
            {
                ImageType.Png => ("image/png", false),
                ImageType.Jpeg => ("image/jpeg", false),
                ImageType.Gif => ("image/gif", false),
                ImageType.Bmp => ("image/bmp", false),
                ImageType.WebP => ("image/webp", false),
                _ => ("image/png", true),
            };

        private void UpdateHeadingStack(int level, string headingText)
        {
            while (_headingStack.Count > 0 && _headingStack[^1].Level >= level)
            {
                _headingStack.RemoveAt(_headingStack.Count - 1);
            }

            _headingStack.Add((level, headingText));
        }

        private void FlushCurrentSection()
        {
            if (_currentBlocks.Count == 0)
            {
                return;
            }

            _sections.Add(new DocumentSection
            {
                Title = _currentTitle,
                HeadingPath = _currentHeadingPath,
                Blocks = _currentBlocks.ToArray(),
            });

            _currentBlocks = [];
        }
    }
}
