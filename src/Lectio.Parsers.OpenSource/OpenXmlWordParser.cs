using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Lectio.Abstractions;
using Lectio.Parsers.OpenSource.Internal;
using Drawing = DocumentFormat.OpenXml.Drawing;
using WpDrawing = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Parses Microsoft Word (<c>.docx</c>) documents using <c>DocumentFormat.OpenXml</c> (MIT),
/// extracting hierarchical heading sections, paragraphs, list items, merged-cell tables, and embedded images.
/// </summary>
public sealed partial class OpenXmlWordParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".docx"];

    private static readonly ParserCapabilities ParserCapabilitiesDeclaration = new()
    {
        SupportsPageRendering = false,
        SupportsChartRendering = false,
        SupportsLegacyFormats = false,
        SupportsFormulaCalculation = false,
    };

    private readonly OpenSourceParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenXmlWordParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits and priority.</param>
    public OpenXmlWordParser(OpenSourceParserOptions? options = null)
    {
        _options = options ?? new OpenSourceParserOptions();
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
        byte[] rawBytes = await StreamReadHelper
            .ReadBytesWithLimitAsync(content, maxBytes, request.FileName, cancellationToken)
            .ConfigureAwait(false);

        string extension = MetadataHelper.GetNormalizedExtension(request.FileName);
        var warnings = new List<string>();
        var extractedMeta = new List<KeyValuePair<string, string>>
        {
            new("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
        };

        IReadOnlyList<DocumentSection> sections;
        if (rawBytes.Length == 0)
        {
            warnings.Add("Word stream is empty (0 bytes).");
            sections = [];
        }
        else
        {
            using var memoryStream = new MemoryStream(rawBytes, writable: false);
            WordprocessingDocument doc;
            try
            {
                doc = WordprocessingDocument.Open(memoryStream, isEditable: false);
            }
            catch (Exception ex) when (!string.IsNullOrEmpty(request.Password) && ex is OpenXmlPackageException or InvalidDataException)
            {
                throw new NotSupportedException(
                    "Password-protected .docx files are not supported by OpenXmlWordParser.",
                    ex);
            }

            using (doc)
            {
                CollectPackageMetadata(doc, extractedMeta);
                sections = ExtractSections(doc, cancellationToken);
            }
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(request.Metadata, extractedMeta);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.Word,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(OpenXmlWordParser),
        };
    }

    private static void CollectPackageMetadata(
        WordprocessingDocument doc,
        List<KeyValuePair<string, string>> metadata)
    {
        var props = doc.PackageProperties;
        if (!string.IsNullOrWhiteSpace(props.Title))
        {
            metadata.Add(new KeyValuePair<string, string>("title", props.Title));
        }

        if (!string.IsNullOrWhiteSpace(props.Creator))
        {
            metadata.Add(new KeyValuePair<string, string>("author", props.Creator));
        }

        if (!string.IsNullOrWhiteSpace(props.Subject))
        {
            metadata.Add(new KeyValuePair<string, string>("subject", props.Subject));
        }
    }

    private static IReadOnlyList<DocumentSection> ExtractSections(
        WordprocessingDocument doc,
        CancellationToken cancellationToken)
    {
        MainDocumentPart? mainPart = doc.MainDocumentPart;
        Body? body = mainPart?.Document?.Body;
        if (mainPart is null || body is null)
        {
            return [];
        }

        Dictionary<string, Style> stylesById = BuildStyleMap(mainPart.StyleDefinitionsPart?.Styles);
        var sections = new List<DocumentSection>();
        var headingStack = new List<(int Level, string Text)>();
        var currentBlocks = new List<DocumentBlock>();
        string? currentTitle = null;
        IReadOnlyList<string> currentHeadingPath = [];

        foreach (OpenXmlElement element in body.ChildElements)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (element)
            {
                case Paragraph paragraph:
                    ProcessParagraph(
                        paragraph,
                        mainPart,
                        stylesById,
                        sections,
                        headingStack,
                        ref currentTitle,
                        ref currentHeadingPath,
                        ref currentBlocks);
                    break;

                case Table table:
                    TableBlock? tableBlock = ParseWordTable(table);
                    if (tableBlock is not null)
                    {
                        currentBlocks.Add(tableBlock);
                    }

                    break;
            }
        }

        FlushSection(currentTitle, currentHeadingPath, currentBlocks, sections);
        return sections;
    }

    private static void ProcessParagraph(
        Paragraph paragraph,
        MainDocumentPart mainPart,
        Dictionary<string, Style> stylesById,
        List<DocumentSection> sections,
        List<(int Level, string Text)> headingStack,
        ref string? currentTitle,
        ref IReadOnlyList<string> currentHeadingPath,
        ref List<DocumentBlock> currentBlocks)
    {
        string text = ExtractParagraphText(paragraph);
        int? headingLevel = DetectHeadingLevel(paragraph, stylesById);

        if (headingLevel is int level && !string.IsNullOrWhiteSpace(text))
        {
            FlushSection(currentTitle, currentHeadingPath, currentBlocks, sections);

            while (headingStack.Count > 0 && headingStack[^1].Level >= level)
            {
                headingStack.RemoveAt(headingStack.Count - 1);
            }

            string trimmedHeading = text.Trim();
            headingStack.Add((level, trimmedHeading));
            currentTitle = trimmedHeading;
            currentHeadingPath = headingStack.Select(static h => h.Text).ToArray();
            currentBlocks = [new HeadingBlock(level, trimmedHeading)];
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            bool isListItem = IsListItemParagraph(paragraph, stylesById);
            currentBlocks.Add(new ParagraphBlock(text.Trim(), isListItem));
        }

        foreach (ImageBlock image in ExtractImagesFromElement(paragraph, mainPart))
        {
            currentBlocks.Add(image);
        }
    }

    private static void FlushSection(
        string? title,
        IReadOnlyList<string> headingPath,
        List<DocumentBlock> blocks,
        List<DocumentSection> sections)
    {
        if (blocks.Count == 0)
        {
            return;
        }

        sections.Add(new DocumentSection
        {
            Title = title,
            HeadingPath = headingPath,
            Blocks = blocks.ToArray(),
        });
    }

    private static Dictionary<string, Style> BuildStyleMap(Styles? styles)
    {
        var map = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        if (styles is null)
        {
            return map;
        }

        foreach (Style style in styles.Elements<Style>())
        {
            string? styleId = style.StyleId?.Value;
            if (!string.IsNullOrWhiteSpace(styleId))
            {
                map[styleId] = style;
            }
        }

        return map;
    }

    private static int? DetectHeadingLevel(Paragraph paragraph, Dictionary<string, Style> stylesById)
    {
        int? directOutline = paragraph.ParagraphProperties?.OutlineLevel?.Val?.Value;
        if (directOutline is >= 0 and <= 5)
        {
            return directOutline.Value + 1;
        }

        string? styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        if (string.IsNullOrWhiteSpace(styleId))
        {
            return null;
        }

        if (TryParseHeadingStyleName(styleId, out int directStyleLevel))
        {
            return directStyleLevel;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentStyleId = styleId;
        while (!string.IsNullOrWhiteSpace(currentStyleId) && visited.Add(currentStyleId))
        {
            if (!stylesById.TryGetValue(currentStyleId, out Style? style))
            {
                break;
            }

            string? styleName = style.StyleName?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(styleName) && TryParseHeadingStyleName(styleName, out int namedLevel))
            {
                return namedLevel;
            }

            int? styleOutline = style.StyleParagraphProperties?.OutlineLevel?.Val?.Value;
            if (styleOutline is >= 0 and <= 5)
            {
                return styleOutline.Value + 1;
            }

            currentStyleId = style.BasedOn?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(currentStyleId) && TryParseHeadingStyleName(currentStyleId, out int basedOnLevel))
            {
                return basedOnLevel;
            }
        }

        return null;
    }

    private static bool TryParseHeadingStyleName(string candidate, out int level)
    {
        level = 0;
        string trimmed = candidate.Trim();

        Match enMatch = EnglishHeadingRegex().Match(trimmed);
        if (enMatch.Success && int.TryParse(enMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int enLevel))
        {
            level = Math.Clamp(enLevel, 1, 6);
            return true;
        }

        Match zhMatch = ChineseHeadingRegex().Match(trimmed);
        if (zhMatch.Success && int.TryParse(zhMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int zhLevel))
        {
            level = Math.Clamp(zhLevel, 1, 6);
            return true;
        }

        if (string.Equals(trimmed, "Title", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "標題", StringComparison.Ordinal))
        {
            level = 1;
            return true;
        }

        if (string.Equals(trimmed, "Subtitle", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "副標題", StringComparison.Ordinal))
        {
            level = 2;
            return true;
        }

        return false;
    }

    private static bool IsListItemParagraph(Paragraph paragraph, Dictionary<string, Style> stylesById)
    {
        NumberingProperties? directNumPr = paragraph.ParagraphProperties?.NumberingProperties;
        if (directNumPr?.NumberingId?.Val?.Value is int directNumId && directNumId != 0)
        {
            return true;
        }

        string? styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        if (string.IsNullOrWhiteSpace(styleId))
        {
            return false;
        }

        if (styleId.Contains("List", StringComparison.OrdinalIgnoreCase) ||
            styleId.Contains("清單", StringComparison.Ordinal))
        {
            return true;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentStyleId = styleId;
        while (!string.IsNullOrWhiteSpace(currentStyleId) && visited.Add(currentStyleId))
        {
            if (!stylesById.TryGetValue(currentStyleId, out Style? style))
            {
                break;
            }

            if (style.StyleParagraphProperties?.NumberingProperties?.NumberingId?.Val?.Value is int styleNumId &&
                styleNumId != 0)
            {
                return true;
            }

            string? styleName = style.StyleName?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(styleName) &&
                (styleName.Contains("List", StringComparison.OrdinalIgnoreCase) ||
                 styleName.Contains("清單", StringComparison.Ordinal)))
            {
                return true;
            }

            currentStyleId = style.BasedOn?.Val?.Value;
        }

        return false;
    }

    private static string ExtractParagraphText(Paragraph paragraph)
    {
        var sb = new StringBuilder();
        AppendTextElements(paragraph, sb);
        return sb.ToString();
    }

    private static void AppendTextElements(OpenXmlElement element, StringBuilder sb)
    {
        foreach (OpenXmlElement child in element.ChildElements)
        {
            switch (child)
            {
                case ParagraphProperties:
                case DeletedRun:
                case Deleted:
                case DocumentFormat.OpenXml.Wordprocessing.Drawing:
                case Picture:
                case AlternateContentFallback:
                    continue;

                case Text textNode:
                    sb.Append(textNode.Text);
                    break;

                case Break:
                case CarriageReturn:
                    sb.Append('\n');
                    break;

                case TabChar:
                    sb.Append('\t');
                    break;

                case NoBreakHyphen:
                    sb.Append('-');
                    break;

                default:
                    AppendTextElements(child, sb);
                    break;
            }
        }
    }

    private static IEnumerable<ImageBlock> ExtractImagesFromElement(OpenXmlElement root, MainDocumentPart mainPart)
    {
        foreach (DocumentFormat.OpenXml.Wordprocessing.Drawing drawing in root.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>())
        {
            if (drawing.Ancestors<AlternateContentFallback>().Any())
            {
                continue;
            }

            WpDrawing.DocProperties? docPr = drawing.Descendants<WpDrawing.DocProperties>().FirstOrDefault();
            string? description = docPr?.Description?.Value;
            string? title = docPr?.Title?.Value;
            string? altText = !string.IsNullOrWhiteSpace(description) ? description.Trim() : (!string.IsNullOrWhiteSpace(title) ? title.Trim() : null);
            string? caption = !string.IsNullOrWhiteSpace(title) && !string.Equals(title.Trim(), altText, StringComparison.Ordinal)
                ? title.Trim()
                : null;

            foreach (Drawing.Blip blip in drawing.Descendants<Drawing.Blip>())
            {
                if (blip.Ancestors<AlternateContentFallback>().Any())
                {
                    continue;
                }

                string? relId = blip.Embed?.Value;
                if (string.IsNullOrWhiteSpace(relId))
                {
                    continue;
                }

                if (!mainPart.TryGetPartById(relId, out OpenXmlPart? part) || part is not ImagePart imagePart)
                {
                    continue;
                }

                byte[] imageBytes = ReadPartBytes(imagePart);
                string mimeType = string.IsNullOrWhiteSpace(imagePart.ContentType)
                    ? "application/octet-stream"
                    : imagePart.ContentType;

                yield return new ImageBlock
                {
                    MimeType = mimeType,
                    AltText = altText,
                    Caption = caption,
                    ImageBytesProvider = ct => ct.IsCancellationRequested
                        ? ValueTask.FromCanceled<ReadOnlyMemory<byte>>(ct)
                        : ValueTask.FromResult<ReadOnlyMemory<byte>>(imageBytes),
                    RequiresVisionAnalysis = true,
                    VisionTaskType = VisionTaskType.GeneralImageOcr,
                };
            }
        }
    }

    private static byte[] ReadPartBytes(OpenXmlPart part)
    {
        using Stream stream = part.GetStream(FileMode.Open, FileAccess.Read);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static TableBlock? ParseWordTable(Table table)
    {
        var tableRows = table.Elements<TableRow>().ToList();
        if (tableRows.Count == 0)
        {
            return null;
        }

        int maxColumns = 0;
        var rowCellsList = new List<List<TableCell>>(tableRows.Count);
        foreach (TableRow row in tableRows)
        {
            var cells = row.Elements<TableCell>().ToList();
            rowCellsList.Add(cells);

            int rowColWidth = 0;
            foreach (TableCell cell in cells)
            {
                rowColWidth += Math.Max(1, cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1);
            }

            if (rowColWidth > maxColumns)
            {
                maxColumns = rowColWidth;
            }
        }

        if (maxColumns == 0)
        {
            return null;
        }

        int rowCount = rowCellsList.Count;
        var grid = new TableGridCell[rowCount, maxColumns];
        for (int r = 0; r < rowCount; r++)
        {
            for (int c = 0; c < maxColumns; c++)
            {
                grid[r, c] = new TableGridCell();
            }
        }

        int[] verticalOriginRowByCol = new int[maxColumns];
        Array.Fill(verticalOriginRowByCol, -1);

        bool hasMergedCells = false;

        for (int r = 0; r < rowCount; r++)
        {
            int col = 0;
            foreach (TableCell cell in rowCellsList[r])
            {
                if (col >= maxColumns)
                {
                    break;
                }

                TableCellProperties? tcPr = cell.TableCellProperties;
                int colSpan = Math.Clamp(tcPr?.GridSpan?.Val?.Value ?? 1, 1, maxColumns - col);
                if (colSpan > 1)
                {
                    hasMergedCells = true;
                }

                VerticalMerge? vMerge = tcPr?.VerticalMerge;
                bool isVerticalContinuation = vMerge is not null &&
                    (vMerge.Val is null || vMerge.Val.Value != MergedCellValues.Restart);

                if (isVerticalContinuation && verticalOriginRowByCol[col] >= 0)
                {
                    hasMergedCells = true;
                    int originRow = verticalOriginRowByCol[col];
                    grid[originRow, col].RowSpan++;

                    for (int offset = 0; offset < colSpan; offset++)
                    {
                        grid[r, col + offset].IsCovered = true;
                    }
                }
                else
                {
                    string cellText = ExtractCellText(cell);
                    TableGridCell gridCell = grid[r, col];
                    gridCell.Text = cellText;
                    gridCell.ColSpan = colSpan;
                    gridCell.RowSpan = 1;
                    gridCell.IsCovered = false;

                    for (int offset = 1; offset < colSpan; offset++)
                    {
                        grid[r, col + offset].IsCovered = true;
                    }

                    bool isVerticalRestart = vMerge?.Val?.Value == MergedCellValues.Restart;
                    for (int offset = 0; offset < colSpan; offset++)
                    {
                        verticalOriginRowByCol[col + offset] = isVerticalRestart ? r : -1;
                    }
                }

                col += colSpan;
            }
        }

        TableFormattingHelper.PopulateExpandedValues(grid);
        return TableFormattingHelper.BuildTableBlock(
            grid,
            hasMergedCells,
            startRowIndex: !hasMergedCells && rowCount > 1 ? 2 : null);
    }

    private static string ExtractCellText(TableCell cell)
    {
        var paragraphs = new List<string>();
        foreach (Paragraph p in cell.Elements<Paragraph>())
        {
            string text = ExtractParagraphText(p).Trim();
            if (text.Length > 0)
            {
                paragraphs.Add(text);
            }
        }

        return string.Join('\n', paragraphs);
    }

    [GeneratedRegex(@"^heading\s*([1-6])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishHeadingRegex();

    [GeneratedRegex(@"^標題\s*([1-6])$", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseHeadingRegex();
}
