using System.Globalization;
using ClosedXML.Excel;
using Lectio.Abstractions;
using Lectio.Parsers.OpenSource.Internal;
using NPOI.HSSF.Record.Crypto;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.SS.Util;

namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Parses Excel workbooks (<c>.xlsx</c> via <c>ClosedXML</c>, <c>.xls</c> via <c>NPOI</c>) into structured
/// <see cref="TableBlock"/> sections, filtering hidden sheets and blank rows/columns, preserving merged cells
/// as HTML <c>&lt;table&gt;</c> markup, and reading cached formula values safely.
/// </summary>
public sealed class OpenSourceExcelParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".xlsx", ".xls"];

    private static readonly ParserCapabilities ParserCapabilitiesDeclaration = new()
    {
        SupportsPageRendering = false,
        SupportsChartRendering = false,
        SupportsLegacyFormats = true,
        SupportsFormulaCalculation = false,
    };

    private readonly OpenSourceParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenSourceExcelParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits and priority.</param>
    public OpenSourceExcelParser(OpenSourceParserOptions? options = null)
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
            warnings.Add("Excel stream is empty (0 bytes).");
            sections = [];
        }
        else if (extension == ".xls")
        {
            sections = ParseXlsWorkbook(rawBytes, request.Password, extractedMeta, cancellationToken);
        }
        else
        {
            sections = ParseXlsxWorkbook(rawBytes, request.Password, extractedMeta, cancellationToken);
        }

        extractedMeta.Add(new KeyValuePair<string, string>(
            "visibleSheetCount",
            sections.Count.ToString(CultureInfo.InvariantCulture)));

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(request.Metadata, extractedMeta);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.Excel,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(OpenSourceExcelParser),
        };
    }

    private static IReadOnlyList<DocumentSection> ParseXlsxWorkbook(
        byte[] rawBytes,
        string? password,
        List<KeyValuePair<string, string>> metadata,
        CancellationToken cancellationToken)
    {
        if (ParseFailures.IsCompoundFile(rawBytes))
        {
            throw ParseFailures.PasswordProtected("Excel", !string.IsNullOrEmpty(password));
        }

        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            return ParseXlsxWorkbookCore(ms, metadata, cancellationToken);
        }
        catch (Exception ex) when (OpenXmlFailureClassifier.IsDamagedPackage(ex))
        {
            throw ParseFailures.Corrupted("Excel", ex);
        }
    }

    private static IReadOnlyList<DocumentSection> ParseXlsxWorkbookCore(
        MemoryStream ms,
        List<KeyValuePair<string, string>> metadata,
        CancellationToken cancellationToken)
    {
        using (var workbook = new XLWorkbook(ms, new LoadOptions { RecalculateAllFormulas = false }))
        {
            if (!string.IsNullOrWhiteSpace(workbook.Properties.Title))
            {
                metadata.Add(new KeyValuePair<string, string>("title", workbook.Properties.Title));
            }

            if (!string.IsNullOrWhiteSpace(workbook.Properties.Author))
            {
                metadata.Add(new KeyValuePair<string, string>("author", workbook.Properties.Author));
            }

            var sections = new List<DocumentSection>();
            foreach (IXLWorksheet worksheet in workbook.Worksheets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (worksheet.Visibility != XLWorksheetVisibility.Visible)
                {
                    continue;
                }

                DocumentSection? section = ExtractXlsxWorksheet(worksheet);
                if (section is not null)
                {
                    sections.Add(section);
                }
            }

            return sections;
        }
    }

    private static DocumentSection? ExtractXlsxWorksheet(IXLWorksheet worksheet)
    {
        IXLCell? firstUsed = worksheet.FirstCellUsed();
        IXLCell? lastUsed = worksheet.LastCellUsed();
        if (firstUsed is null || lastUsed is null)
        {
            return null;
        }

        int minRow = firstUsed.Address.RowNumber;
        int maxRow = lastUsed.Address.RowNumber;
        int minCol = firstUsed.Address.ColumnNumber;
        int maxCol = lastUsed.Address.ColumnNumber;

        var rawValues = new Dictionary<(int Row, int Col), string>();
        var nonEmptyRows = new HashSet<int>();
        var nonEmptyCols = new HashSet<int>();

        for (int r = minRow; r <= maxRow; r++)
        {
            for (int c = minCol; c <= maxCol; c++)
            {
                IXLCell cell = worksheet.Cell(r, c);
                string value = ExtractXlsxCellValue(cell);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    rawValues[(r, c)] = value;
                    nonEmptyRows.Add(r);
                    nonEmptyCols.Add(c);
                }
            }
        }

        if (nonEmptyRows.Count == 0 || nonEmptyCols.Count == 0)
        {
            return null;
        }

        var mergedRegions = new List<MergedBox>();
        foreach (IXLRange range in worksheet.MergedRanges)
        {
            IXLRangeAddress addr = range.RangeAddress;
            int r1 = addr.FirstAddress.RowNumber;
            int c1 = addr.FirstAddress.ColumnNumber;
            int r2 = addr.LastAddress.RowNumber;
            int c2 = addr.LastAddress.ColumnNumber;

            if (r2 < minRow || r1 > maxRow || c2 < minCol || c1 > maxCol)
            {
                continue;
            }

            if (r2 > r1 || c2 > c1)
            {
                mergedRegions.Add(new MergedBox(r1, c1, r2, c2));
            }
        }

        return BuildSheetSection(worksheet.Name, rawValues, nonEmptyRows, nonEmptyCols, mergedRegions);
    }

    private static string ExtractXlsxCellValue(IXLCell cell)
    {
        if (cell.HasFormula)
        {
            return FormatXlCellValue(cell.CachedValue);
        }

        try
        {
            return cell.GetFormattedString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return FormatXlCellValue(cell.CachedValue);
        }
    }

    private static string FormatXlCellValue(XLCellValue value)
    {
        if (value.IsBlank)
        {
            return string.Empty;
        }

        if (value.IsText)
        {
            return value.GetText();
        }

        if (value.IsNumber)
        {
            return value.GetNumber().ToString(CultureInfo.InvariantCulture);
        }

        if (value.IsBoolean)
        {
            return value.GetBoolean() ? "TRUE" : "FALSE";
        }

        if (value.IsDateTime)
        {
            DateTime dt = value.GetDateTime();
            return dt.TimeOfDay == TimeSpan.Zero
                ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        if (value.IsTimeSpan)
        {
            return value.GetTimeSpan().ToString("c", CultureInfo.InvariantCulture);
        }

        if (value.IsError)
        {
            return value.GetError().ToString();
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<DocumentSection> ParseXlsWorkbook(
        byte[] rawBytes,
        string? password,
        List<KeyValuePair<string, string>> metadata,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream(rawBytes, writable: false);

        HSSFWorkbook workbook;
        try
        {
            Biff8EncryptionKey.CurrentUserPassword = string.IsNullOrEmpty(password) ? null : password;
            workbook = new HSSFWorkbook(ms);
        }
        catch (NPOI.EncryptedDocumentException ex)
        {
            throw ParseFailures.PasswordProtected("Excel", !string.IsNullOrEmpty(password), ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or LectioException))
        {
            // The input is an in-memory copy, so any load failure means the bytes are not a readable BIFF workbook.
            throw ParseFailures.Corrupted("Excel", ex);
        }
        finally
        {
            Biff8EncryptionKey.CurrentUserPassword = null;
        }

        using (workbook)
        {
            var formatter = new DataFormatter(CultureInfo.InvariantCulture)
            {
                UseCachedValuesForFormulaCells = true,
            };

            var sections = new List<DocumentSection>();
            for (int i = 0; i < workbook.NumberOfSheets; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (workbook.IsSheetHidden(i) || workbook.IsSheetVeryHidden(i))
                {
                    continue;
                }

                ISheet sheet = workbook.GetSheetAt(i);
                DocumentSection? section = ExtractXlsSheet(sheet, formatter);
                if (section is not null)
                {
                    sections.Add(section);
                }
            }

            if (workbook.SummaryInformation is not null)
            {
                if (!string.IsNullOrWhiteSpace(workbook.SummaryInformation.Title))
                {
                    metadata.Add(new KeyValuePair<string, string>("title", workbook.SummaryInformation.Title));
                }

                if (!string.IsNullOrWhiteSpace(workbook.SummaryInformation.Author))
                {
                    metadata.Add(new KeyValuePair<string, string>("author", workbook.SummaryInformation.Author));
                }
            }

            return sections;
        }
    }

    private static DocumentSection? ExtractXlsSheet(ISheet sheet, DataFormatter formatter)
    {
        var rawValues = new Dictionary<(int Row, int Col), string>();
        var nonEmptyRows = new HashSet<int>();
        var nonEmptyCols = new HashSet<int>();

        for (int r = sheet.FirstRowNum; r <= sheet.LastRowNum; r++)
        {
            IRow? row = sheet.GetRow(r);
            if (row is null || row.FirstCellNum < 0)
            {
                continue;
            }

            int oneBasedRow = r + 1;
            for (int c = row.FirstCellNum; c < row.LastCellNum; c++)
            {
                ICell? cell = row.GetCell(c);
                if (cell is null)
                {
                    continue;
                }

                string value = ExtractXlsCellValue(cell, formatter);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    int oneBasedCol = c + 1;
                    rawValues[(oneBasedRow, oneBasedCol)] = value;
                    nonEmptyRows.Add(oneBasedRow);
                    nonEmptyCols.Add(oneBasedCol);
                }
            }
        }

        if (nonEmptyRows.Count == 0 || nonEmptyCols.Count == 0)
        {
            return null;
        }

        var mergedRegions = new List<MergedBox>();
        foreach (CellRangeAddress region in sheet.MergedRegions)
        {
            if (region.LastRow > region.FirstRow || region.LastColumn > region.FirstColumn)
            {
                mergedRegions.Add(new MergedBox(
                    region.FirstRow + 1,
                    region.FirstColumn + 1,
                    region.LastRow + 1,
                    region.LastColumn + 1));
            }
        }

        return BuildSheetSection(sheet.SheetName, rawValues, nonEmptyRows, nonEmptyCols, mergedRegions);
    }

    private static string ExtractXlsCellValue(ICell cell, DataFormatter formatter)
    {
        if (cell.CellType == CellType.Formula)
        {
            CellType cachedType = cell.CachedFormulaResultType;
            switch (cachedType)
            {
                case CellType.Blank:
                    return string.Empty;
                case CellType.Error:
                    return $"#ERR({cell.ErrorCellValue})";
                case CellType.Boolean:
                    return cell.BooleanCellValue ? "TRUE" : "FALSE";
                case CellType.String:
                    return cell.StringCellValue ?? string.Empty;
                case CellType.Numeric:
                    try
                    {
                        return formatter.FormatCellValue(cell);
                    }
                    catch
                    {
                        return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture);
                    }
            }
        }

        try
        {
            return formatter.FormatCellValue(cell);
        }
        catch
        {
            return cell.ToString() ?? string.Empty;
        }
    }

    private static DocumentSection BuildSheetSection(
        string sheetName,
        Dictionary<(int Row, int Col), string> rawValues,
        HashSet<int> nonEmptyRows,
        HashSet<int> nonEmptyCols,
        List<MergedBox> mergedRegions)
    {
        int[] keptRows = [.. nonEmptyRows.Order()];
        int[] keptCols = [.. nonEmptyCols.Order()];

        var rowToGrid = new Dictionary<int, int>(keptRows.Length);
        for (int i = 0; i < keptRows.Length; i++)
        {
            rowToGrid[keptRows[i]] = i;
        }

        var colToGrid = new Dictionary<int, int>(keptCols.Length);
        for (int i = 0; i < keptCols.Length; i++)
        {
            colToGrid[keptCols[i]] = i;
        }

        int gridRows = keptRows.Length;
        int gridCols = keptCols.Length;
        var grid = new TableGridCell[gridRows, gridCols];
        for (int r = 0; r < gridRows; r++)
        {
            for (int c = 0; c < gridCols; c++)
            {
                rawValues.TryGetValue((keptRows[r], keptCols[c]), out string? text);
                grid[r, c] = new TableGridCell
                {
                    Text = text ?? string.Empty,
                };
            }
        }

        bool hasMergedCells = false;
        foreach (MergedBox region in mergedRegions)
        {
            var spannedRows = new List<int>();
            for (int i = 0; i < keptRows.Length; i++)
            {
                if (keptRows[i] >= region.FirstRow && keptRows[i] <= region.LastRow)
                {
                    spannedRows.Add(i);
                }
            }

            var spannedCols = new List<int>();
            for (int i = 0; i < keptCols.Length; i++)
            {
                if (keptCols[i] >= region.FirstCol && keptCols[i] <= region.LastCol)
                {
                    spannedCols.Add(i);
                }
            }

            if (spannedRows.Count == 0 || spannedCols.Count == 0)
            {
                continue;
            }

            if (spannedRows.Count == 1 && spannedCols.Count == 1)
            {
                continue;
            }

            hasMergedCells = true;
            int topGridRow = spannedRows[0];
            int leftGridCol = spannedCols[0];

            rawValues.TryGetValue((region.FirstRow, region.FirstCol), out string? originText);
            if (!string.IsNullOrEmpty(originText) && string.IsNullOrEmpty(grid[topGridRow, leftGridCol].Text))
            {
                grid[topGridRow, leftGridCol].Text = originText;
            }

            grid[topGridRow, leftGridCol].RowSpan = spannedRows.Count;
            grid[topGridRow, leftGridCol].ColSpan = spannedCols.Count;

            foreach (int rIdx in spannedRows)
            {
                foreach (int cIdx in spannedCols)
                {
                    if (rIdx == topGridRow && cIdx == leftGridCol)
                    {
                        continue;
                    }

                    grid[rIdx, cIdx].IsCovered = true;
                }
            }
        }

        TableFormattingHelper.PopulateExpandedValues(grid);

        int? startRowIndex = gridRows > 1 ? keptRows[1] : null;
        TableBlock tableBlock = TableFormattingHelper.BuildTableBlock(
            grid,
            hasMergedCells,
            sheetName: sheetName,
            startRowIndex: startRowIndex);

        return new DocumentSection
        {
            Title = sheetName,
            SheetName = sheetName,
            Blocks = [tableBlock],
        };
    }

    private readonly record struct MergedBox(int FirstRow, int FirstCol, int LastRow, int LastCol);
}
