using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using Lectio.Abstractions;
using Lectio.Parsers.OpenSource.Internal;
using Drawing = DocumentFormat.OpenXml.Drawing;

namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Parses Microsoft PowerPoint (<c>.pptx</c>) presentations using <c>DocumentFormat.OpenXml</c> (MIT),
/// preserving slide order from <see cref="SlideIdList"/> and extracting titles, text shapes, tables,
/// embedded images, and speaker notes.
/// </summary>
public sealed class OpenXmlPowerPointParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".pptx"];

    private static readonly ParserCapabilities ParserCapabilitiesDeclaration = new()
    {
        SupportsPageRendering = false,
        SupportsChartRendering = false,
        SupportsLegacyFormats = false,
        SupportsFormulaCalculation = false,
    };

    private readonly OpenSourceParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenXmlPowerPointParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits and priority.</param>
    public OpenXmlPowerPointParser(OpenSourceParserOptions? options = null)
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
            warnings.Add("PowerPoint stream is empty (0 bytes).");
            sections = [];
        }
        else
        {
            using var memoryStream = new MemoryStream(rawBytes, writable: false);
            PresentationDocument doc;
            try
            {
                doc = PresentationDocument.Open(memoryStream, isEditable: false);
            }
            catch (Exception ex) when (!string.IsNullOrEmpty(request.Password) && ex is OpenXmlPackageException or InvalidDataException)
            {
                throw new NotSupportedException(
                    "Password-protected .pptx files are not supported by OpenXmlPowerPointParser.",
                    ex);
            }

            using (doc)
            {
                CollectPackageMetadata(doc, extractedMeta);
                sections = ExtractSlides(doc, cancellationToken);
                extractedMeta.Add(new KeyValuePair<string, string>(
                    "slideCount",
                    sections.Count.ToString(CultureInfo.InvariantCulture)));
            }
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(request.Metadata, extractedMeta);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.PowerPoint,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(OpenXmlPowerPointParser),
        };
    }

    private static void CollectPackageMetadata(
        PresentationDocument doc,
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
    }

    private static IReadOnlyList<DocumentSection> ExtractSlides(
        PresentationDocument doc,
        CancellationToken cancellationToken)
    {
        PresentationPart? presentationPart = doc.PresentationPart;
        SlideIdList? slideIdList = presentationPart?.Presentation?.SlideIdList;
        if (presentationPart is null || slideIdList is null)
        {
            return [];
        }

        var sections = new List<DocumentSection>();
        int slideNumber = 0;

        foreach (SlideId slideId in slideIdList.ChildElements.OfType<SlideId>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? relId = slideId.RelationshipId?.Value;
            if (string.IsNullOrWhiteSpace(relId))
            {
                continue;
            }

            if (!presentationPart.TryGetPartById(relId, out OpenXmlPart? part) || part is not SlidePart slidePart)
            {
                continue;
            }

            slideNumber++;
            sections.Add(ParseSlide(slidePart, slideNumber));
        }

        return sections;
    }

    private static DocumentSection ParseSlide(SlidePart slidePart, int slideNumber)
    {
        string? slideTitle = null;
        var blocks = new List<DocumentBlock>();

        ShapeTree? shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree;
        if (shapeTree is not null)
        {
            TraverseShapeContainer(shapeTree, slidePart, ref slideTitle, blocks);
        }

        string? speakerNotes = ExtractSpeakerNotes(slidePart.NotesSlidePart);

        return new DocumentSection
        {
            Title = slideTitle,
            SlideNumber = slideNumber,
            Blocks = blocks,
            SpeakerNotes = speakerNotes,
        };
    }

    private static void TraverseShapeContainer(
        OpenXmlElement container,
        SlidePart slidePart,
        ref string? slideTitle,
        List<DocumentBlock> blocks)
    {
        foreach (OpenXmlElement child in container.ChildElements)
        {
            switch (child)
            {
                case Shape shape:
                    ProcessShape(shape, ref slideTitle, blocks);
                    break;

                case Picture picture:
                    ImageBlock? imageBlock = ExtractPicture(picture, slidePart);
                    if (imageBlock is not null)
                    {
                        blocks.Add(imageBlock);
                    }

                    break;

                case GraphicFrame graphicFrame:
                    foreach (Drawing.Table table in graphicFrame.Descendants<Drawing.Table>())
                    {
                        TableBlock? tableBlock = ParseDrawingTable(table);
                        if (tableBlock is not null)
                        {
                            blocks.Add(tableBlock);
                        }
                    }

                    break;

                case GroupShape groupShape:
                    TraverseShapeContainer(groupShape, slidePart, ref slideTitle, blocks);
                    break;
            }
        }
    }

    private static void ProcessShape(
        Shape shape,
        ref string? slideTitle,
        List<DocumentBlock> blocks)
    {
        TextBody? textBody = shape.TextBody;
        if (textBody is null)
        {
            return;
        }

        PlaceholderValues? placeholderType = shape.NonVisualShapeProperties?
            .ApplicationNonVisualDrawingProperties?
            .PlaceholderShape?
            .Type?
            .Value;

        bool isTitlePlaceholder = placeholderType is not null &&
            (placeholderType.Value == PlaceholderValues.Title ||
             placeholderType.Value == PlaceholderValues.CenteredTitle);

        var extractedParagraphs = new List<(string Text, bool IsListItem)>();
        foreach (Drawing.Paragraph paragraph in textBody.Elements<Drawing.Paragraph>())
        {
            string text = ExtractDrawingParagraphText(paragraph).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            bool isListItem = !isTitlePlaceholder && IsDrawingListParagraph(paragraph);
            extractedParagraphs.Add((text, isListItem));
        }

        if (extractedParagraphs.Count == 0)
        {
            return;
        }

        if (isTitlePlaceholder && slideTitle is null)
        {
            slideTitle = string.Join(' ', extractedParagraphs.Select(static p => p.Text));
            return;
        }

        foreach ((string text, bool isListItem) in extractedParagraphs)
        {
            blocks.Add(new ParagraphBlock(text, isListItem));
        }
    }

    private static bool IsDrawingListParagraph(Drawing.Paragraph paragraph)
    {
        Drawing.ParagraphProperties? pPr = paragraph.ParagraphProperties;
        if (pPr is null || pPr.GetFirstChild<Drawing.NoBullet>() is not null)
        {
            return false;
        }

        return pPr.GetFirstChild<Drawing.CharacterBullet>() is not null ||
               pPr.GetFirstChild<Drawing.AutoNumberedBullet>() is not null ||
               pPr.GetFirstChild<Drawing.PictureBullet>() is not null;
    }

    private static string ExtractDrawingParagraphText(Drawing.Paragraph paragraph)
    {
        var sb = new StringBuilder();
        foreach (OpenXmlElement child in paragraph.ChildElements)
        {
            switch (child)
            {
                case Drawing.Run run when run.Text is not null:
                    sb.Append(run.Text.Text);
                    break;

                case Drawing.Field field when field.Text is not null:
                    sb.Append(field.Text.Text);
                    break;

                case Drawing.Break:
                    sb.Append('\n');
                    break;
            }
        }

        return sb.ToString();
    }

    private static ImageBlock? ExtractPicture(Picture picture, SlidePart slidePart)
    {
        string? relId = picture.BlipFill?.Blip?.Embed?.Value;
        if (string.IsNullOrWhiteSpace(relId))
        {
            return null;
        }

        if (!slidePart.TryGetPartById(relId, out OpenXmlPart? part) || part is not ImagePart imagePart)
        {
            return null;
        }

        NonVisualDrawingProperties? nvPr = picture.NonVisualPictureProperties?.NonVisualDrawingProperties;
        string? description = nvPr?.Description?.Value;
        string? title = nvPr?.Title?.Value;
        string? altText = !string.IsNullOrWhiteSpace(description)
            ? description.Trim()
            : (!string.IsNullOrWhiteSpace(title) ? title.Trim() : null);
        string? caption = !string.IsNullOrWhiteSpace(title) && !string.Equals(title.Trim(), altText, StringComparison.Ordinal)
            ? title.Trim()
            : null;

        byte[] imageBytes = ReadPartBytes(imagePart);
        string mimeType = string.IsNullOrWhiteSpace(imagePart.ContentType)
            ? "application/octet-stream"
            : imagePart.ContentType;

        return new ImageBlock
        {
            MimeType = mimeType,
            AltText = altText,
            Caption = caption,
            ImageBytesProvider = ct => ct.IsCancellationRequested
                ? ValueTask.FromCanceled<ReadOnlyMemory<byte>>(ct)
                : ValueTask.FromResult<ReadOnlyMemory<byte>>(imageBytes),
            RequiresVisionAnalysis = true,
            VisionTaskType = VisionTaskType.SlideDiagramDescribe,
        };
    }

    private static byte[] ReadPartBytes(OpenXmlPart part)
    {
        using Stream stream = part.GetStream(FileMode.Open, FileAccess.Read);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static TableBlock? ParseDrawingTable(Drawing.Table table)
    {
        var rows = table.Elements<Drawing.TableRow>().ToList();
        if (rows.Count == 0)
        {
            return null;
        }

        var rowCellsList = new List<List<Drawing.TableCell>>(rows.Count);
        int colCount = 0;
        foreach (Drawing.TableRow row in rows)
        {
            var cells = row.Elements<Drawing.TableCell>().ToList();
            rowCellsList.Add(cells);
            if (cells.Count > colCount)
            {
                colCount = cells.Count;
            }
        }

        if (colCount == 0)
        {
            return null;
        }

        int rowCount = rowCellsList.Count;
        var grid = new TableGridCell[rowCount, colCount];
        for (int r = 0; r < rowCount; r++)
        {
            for (int c = 0; c < colCount; c++)
            {
                grid[r, c] = new TableGridCell();
            }
        }

        bool hasMergedCells = false;
        for (int r = 0; r < rowCount; r++)
        {
            List<Drawing.TableCell> cells = rowCellsList[r];
            for (int c = 0; c < cells.Count && c < colCount; c++)
            {
                Drawing.TableCell cell = cells[c];
                bool isHMerge = cell.HorizontalMerge?.Value == true;
                bool isVMerge = cell.VerticalMerge?.Value == true;

                if (isHMerge || isVMerge)
                {
                    hasMergedCells = true;
                    grid[r, c].IsCovered = true;
                    continue;
                }

                int colSpan = Math.Clamp(cell.GridSpan?.Value ?? 1, 1, colCount - c);
                int rowSpan = Math.Clamp(cell.RowSpan?.Value ?? 1, 1, rowCount - r);
                if (colSpan > 1 || rowSpan > 1)
                {
                    hasMergedCells = true;
                }

                grid[r, c].Text = ExtractDrawingCellText(cell);
                grid[r, c].ColSpan = colSpan;
                grid[r, c].RowSpan = rowSpan;
                grid[r, c].IsCovered = false;
            }
        }

        // Ensure continuation cells covered by GridSpan/RowSpan (even if hMerge/vMerge was omitted) are marked covered.
        for (int r = 0; r < rowCount; r++)
        {
            for (int c = 0; c < colCount; c++)
            {
                TableGridCell cell = grid[r, c];
                if (cell.IsCovered)
                {
                    continue;
                }

                for (int rr = r; rr < Math.Min(rowCount, r + cell.RowSpan); rr++)
                {
                    for (int cc = c; cc < Math.Min(colCount, c + cell.ColSpan); cc++)
                    {
                        if (rr != r || cc != c)
                        {
                            grid[rr, cc].IsCovered = true;
                        }
                    }
                }
            }
        }

        TableFormattingHelper.PopulateExpandedValues(grid);
        return TableFormattingHelper.BuildTableBlock(
            grid,
            hasMergedCells,
            startRowIndex: !hasMergedCells && rowCount > 1 ? 2 : null);
    }

    private static string ExtractDrawingCellText(Drawing.TableCell cell)
    {
        Drawing.TextBody? textBody = cell.TextBody;
        if (textBody is null)
        {
            return string.Empty;
        }

        var paragraphs = new List<string>();
        foreach (Drawing.Paragraph paragraph in textBody.Elements<Drawing.Paragraph>())
        {
            string text = ExtractDrawingParagraphText(paragraph).Trim();
            if (text.Length > 0)
            {
                paragraphs.Add(text);
            }
        }

        return string.Join('\n', paragraphs);
    }

    private static string? ExtractSpeakerNotes(NotesSlidePart? notesSlidePart)
    {
        ShapeTree? shapeTree = notesSlidePart?.NotesSlide?.CommonSlideData?.ShapeTree;
        if (shapeTree is null)
        {
            return null;
        }

        var lines = new List<string>();
        foreach (Shape shape in shapeTree.Descendants<Shape>())
        {
            PlaceholderValues? placeholderType = shape.NonVisualShapeProperties?
                .ApplicationNonVisualDrawingProperties?
                .PlaceholderShape?
                .Type?
                .Value;

            if (placeholderType is not null &&
                (placeholderType.Value == PlaceholderValues.SlideImage ||
                 placeholderType.Value == PlaceholderValues.SlideNumber ||
                 placeholderType.Value == PlaceholderValues.Header ||
                 placeholderType.Value == PlaceholderValues.Footer ||
                 placeholderType.Value == PlaceholderValues.DateAndTime))
            {
                continue;
            }

            if (shape.TextBody is null)
            {
                continue;
            }

            foreach (Drawing.Paragraph paragraph in shape.TextBody.Elements<Drawing.Paragraph>())
            {
                string text = ExtractDrawingParagraphText(paragraph).Trim();
                if (text.Length > 0)
                {
                    lines.Add(text);
                }
            }
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }
}
