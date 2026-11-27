using System.Globalization;
using Aspose.Cells;
using Aspose.Cells.Charts;
using Aspose.Cells.Drawing;
using Aspose.Cells.Rendering;
using Lectio.Abstractions;
using Lectio.Parsers.Aspose.Internal;
using CellsLoadOptions = Aspose.Cells.LoadOptions;

namespace Lectio.Parsers.Aspose;

/// <summary>
/// Enterprise spreadsheet parser powered by <c>Aspose.Cells</c> supporting <c>.xls</c>, <c>.xlsx</c>,
/// <c>.xlsm</c>, and <c>.ods</c> with formula calculation, hidden and evaluation-sheet filtering,
/// merged-cell HTML tables, and deferred chart-to-PNG rendering.
/// </summary>
public sealed class AsposeExcelParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".xls", ".xlsx", ".xlsm", ".ods"];

    private static readonly ParserCapabilities ParserCaps = new()
    {
        SupportsPageRendering = false,
        SupportsChartRendering = true,
        SupportsLegacyFormats = true,
        SupportsFormulaCalculation = true,
    };

    private readonly AsposeParserOptions _options;
    private readonly AsposeLicenseBootstrapper _licenseBootstrapper;

    /// <summary>
    /// Initializes a new instance of <see cref="AsposeExcelParser"/>.
    /// </summary>
    /// <param name="options">Optional parser configuration controlling size limits, priority, and chart DPI.</param>
    /// <param name="licenseBootstrapper">Optional shared license and font bootstrapper.</param>
    public AsposeExcelParser(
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

        using Workbook workbook = LoadWorkbook(rawBytes, request.FileName, request.Password);

        if (request.CalculateFormulas)
        {
            try
            {
                workbook.CalculateFormula();
            }
            catch (Exception ex)
            {
                warnings.Add($"Formula calculation failed for '{request.FileName}': {ex.Message}");
            }
        }

        var sections = new List<DocumentSection>();
        int visibleSheetCount = 0;

        for (int sheetIndex = 0; sheetIndex < workbook.Worksheets.Count; sheetIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Worksheet sheet = workbook.Worksheets[sheetIndex];
            if (_options.FilterEvaluationWatermark && IsEvaluationWarningWorksheet(sheet))
            {
                continue;
            }

            if (!_options.IncludeHiddenWorksheets &&
                (!sheet.IsVisible || sheet.VisibilityType != VisibilityType.Visible))
            {
                continue;
            }

            visibleSheetCount++;
            DocumentSection? section = ExtractWorksheetSection(
                sheet,
                sheetIndex,
                rawBytes,
                request.Password,
                request.CalculateFormulas);

            if (section is not null)
            {
                sections.Add(section);
            }
        }

        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("title", workbook.BuiltInDocumentProperties.Title ?? string.Empty),
                new KeyValuePair<string, string>("author", workbook.BuiltInDocumentProperties.Author ?? string.Empty),
                new KeyValuePair<string, string>("worksheetCount", visibleSheetCount.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = MetadataHelper.GetNormalizedExtension(request.FileName),
            DocumentKind = DocumentKind.Excel,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(AsposeExcelParser),
        };
    }

    private DocumentSection? ExtractWorksheetSection(
        Worksheet sheet,
        int sheetIndex,
        byte[] rawBytes,
        string? password,
        bool calculateFormulas)
    {
        var blocks = new List<DocumentBlock>();

        TableBlock? tableBlock = ExtractWorksheetTable(sheet);
        if (tableBlock is not null)
        {
            blocks.Add(tableBlock);
        }

        for (int chartIndex = 0; chartIndex < sheet.Charts.Count; chartIndex++)
        {
            Chart chart = sheet.Charts[chartIndex];
            string caption = ResolveChartCaption(chart, chartIndex);
            int capturedChartIndex = chartIndex;
            int chartDpi = Math.Clamp(_options.ExcelChartRenderDpi, 72, 600);

            blocks.Add(new ImageBlock
            {
                MimeType = "image/png",
                Caption = caption,
                RequiresVisionAnalysis = true,
                VisionTaskType = VisionTaskType.ChartSummary,
                ImageBytesProvider = ct => RenderChartPngAsync(
                    rawBytes,
                    password,
                    sheetIndex,
                    capturedChartIndex,
                    calculateFormulas,
                    chartDpi,
                    ct),
            });
        }

        if (blocks.Count == 0)
        {
            return null;
        }

        return new DocumentSection
        {
            Title = sheet.Name,
            SheetName = sheet.Name,
            Blocks = blocks,
        };
    }

    private static TableBlock? ExtractWorksheetTable(Worksheet sheet)
    {
        Cells cells = sheet.Cells;
        int maxDataRow = cells.MaxDataRow;
        int maxDataCol = cells.MaxDataColumn;
        if (maxDataRow < 0 || maxDataCol < 0)
        {
            return null;
        }

        CellArea[] mergedAreas = cells.GetMergedAreas() ?? [];

        int minRow = int.MaxValue;
        int maxRow = -1;
        int minCol = int.MaxValue;
        int maxCol = -1;

        for (int r = 0; r <= maxDataRow; r++)
        {
            for (int c = 0; c <= maxDataCol; c++)
            {
                Cell? cell = cells.CheckCell(r, c);
                if (cell is null || string.IsNullOrWhiteSpace(cell.DisplayStringValue))
                {
                    continue;
                }

                if (r < minRow)
                {
                    minRow = r;
                }

                if (r > maxRow)
                {
                    maxRow = r;
                }

                if (c < minCol)
                {
                    minCol = c;
                }

                if (c > maxCol)
                {
                    maxCol = c;
                }
            }
        }

        if (maxRow < minRow || maxCol < minCol)
        {
            return null;
        }

        foreach (CellArea area in mergedAreas)
        {
            if (area.StartRow >= minRow && area.StartRow <= maxRow &&
                area.StartColumn >= minCol && area.StartColumn <= maxCol)
            {
                Cell? origin = cells.CheckCell(area.StartRow, area.StartColumn);
                if (origin is not null && !string.IsNullOrWhiteSpace(origin.DisplayStringValue))
                {
                    if (area.EndRow > maxRow)
                    {
                        maxRow = area.EndRow;
                    }

                    if (area.EndColumn > maxCol)
                    {
                        maxCol = area.EndColumn;
                    }
                }
            }
        }

        int rowCount = maxRow - minRow + 1;
        int colCount = maxCol - minCol + 1;

        var grid = new TableCellEntry?[rowCount][];
        var covered = new bool[rowCount, colCount];
        var spanLookup = new Dictionary<(int Row, int Col), (int RowSpan, int ColSpan)>();

        foreach (CellArea area in mergedAreas)
        {
            if (area.EndRow < minRow || area.StartRow > maxRow ||
                area.EndColumn < minCol || area.StartColumn > maxCol)
            {
                continue;
            }

            int clippedStartRow = Math.Max(minRow, area.StartRow);
            int clippedEndRow = Math.Min(maxRow, area.EndRow);
            int clippedStartCol = Math.Max(minCol, area.StartColumn);
            int clippedEndCol = Math.Min(maxCol, area.EndColumn);

            int rowSpan = clippedEndRow - clippedStartRow + 1;
            int colSpan = clippedEndCol - clippedStartCol + 1;
            if (rowSpan <= 1 && colSpan <= 1)
            {
                continue;
            }

            int localStartRow = clippedStartRow - minRow;
            int localStartCol = clippedStartCol - minCol;
            spanLookup[(localStartRow, localStartCol)] = (rowSpan, colSpan);

            for (int r = localStartRow; r < localStartRow + rowSpan; r++)
            {
                for (int c = localStartCol; c < localStartCol + colSpan; c++)
                {
                    if (r != localStartRow || c != localStartCol)
                    {
                        covered[r, c] = true;
                    }
                }
            }
        }

        for (int r = 0; r < rowCount; r++)
        {
            grid[r] = new TableCellEntry?[colCount];
            for (int c = 0; c < colCount; c++)
            {
                if (covered[r, c])
                {
                    continue;
                }

                Cell? cell = cells.CheckCell(minRow + r, minCol + c);
                string text = cell?.DisplayStringValue?.Trim() ?? string.Empty;

                if (spanLookup.TryGetValue((r, c), out (int RowSpan, int ColSpan) span))
                {
                    grid[r][c] = new TableCellEntry(text, span.RowSpan, span.ColSpan);
                }
                else
                {
                    grid[r][c] = new TableCellEntry(text, 1, 1);
                }
            }
        }

        return TableFormatHelper.BuildTableBlock(
            grid,
            sheetName: sheet.Name,
            baseOneBasedRowIndex: minRow + 1,
            explicitHeaderRowCount: 0,
            caption: null);
    }

    private static Workbook LoadWorkbook(byte[] rawBytes, string fileName, string? password)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            var loadOptions = new CellsLoadOptions();
            if (!string.IsNullOrEmpty(password))
            {
                loadOptions.Password = password;
            }

            return new Workbook(ms, loadOptions);
        }
        catch (CellsException ex) when (ex.Code is ExceptionType.IncorrectPassword or ExceptionType.Permission)
        {
            throw new InvalidOperationException(
                $"Failed to open password-protected workbook '{fileName}': invalid or missing password.",
                ex);
        }
        catch (CellsException ex)
        {
            throw new InvalidOperationException(
                $"Failed to parse spreadsheet '{fileName}': {ex.Message}",
                ex);
        }
    }

    private static ValueTask<ReadOnlyMemory<byte>> RenderChartPngAsync(
        byte[] rawBytes,
        string? password,
        int sheetIndex,
        int chartIndex,
        bool calculateFormulas,
        int dpi,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using Workbook workbook = LoadWorkbook(rawBytes, "embedded-chart", password);
        if (calculateFormulas)
        {
            try
            {
                workbook.CalculateFormula();
            }
            catch
            {
                // Ignore formula calculation errors during deferred chart rendering so cached values still render.
            }
        }

        if (sheetIndex < 0 || sheetIndex >= workbook.Worksheets.Count)
        {
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        Worksheet sheet = workbook.Worksheets[sheetIndex];
        if (chartIndex < 0 || chartIndex >= sheet.Charts.Count)
        {
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        var imageOptions = new ImageOrPrintOptions
        {
            ImageType = ImageType.Png,
            HorizontalResolution = dpi,
            VerticalResolution = dpi,
        };

        using var outMs = new MemoryStream();
        sheet.Charts[chartIndex].ToImage(outMs, imageOptions);
        return ValueTask.FromResult<ReadOnlyMemory<byte>>(outMs.ToArray());
    }

    private static bool IsEvaluationWarningWorksheet(Worksheet sheet) =>
        string.Equals(sheet.Name, "Evaluation Warning", StringComparison.OrdinalIgnoreCase);

    private static string ResolveChartCaption(Chart chart, int chartIndex)
    {
        if (!string.IsNullOrWhiteSpace(chart.Title?.Text))
        {
            return chart.Title.Text.Trim();
        }

        if (!string.IsNullOrWhiteSpace(chart.Name))
        {
            return chart.Name.Trim();
        }

        return $"Chart {chartIndex + 1}";
    }
}
