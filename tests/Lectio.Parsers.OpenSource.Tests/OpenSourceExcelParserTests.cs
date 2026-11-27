using ClosedXML.Excel;
using Lectio.Abstractions;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using Xunit;

namespace Lectio.Parsers.OpenSource.Tests;

public sealed class OpenSourceExcelParserTests
{
    [Fact]
    public void MetadataProperties_MatchOpenSourceCapabilitiesAndPriority()
    {
        var parser = new OpenSourceExcelParser();

        Assert.Equal([".xlsx", ".xls"], parser.SupportedExtensions);
        Assert.Equal(100, parser.Priority);
        Assert.False(parser.Capabilities.SupportsPageRendering);
        Assert.False(parser.Capabilities.SupportsChartRendering);
        Assert.True(parser.Capabilities.SupportsLegacyFormats);
        Assert.False(parser.Capabilities.SupportsFormulaCalculation);
    }

    [Fact]
    public async Task ParseAsync_XlsxWithHiddenSheetMergedCellsAndFormulas_ExtractsVisibleSheetsCorrectly()
    {
        byte[] xlsxBytes = CreateTestXlsx();
        using var stream = new MemoryStream(xlsxBytes);
        var parser = new OpenSourceExcelParser();

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("financials.xlsx"));

        Assert.Equal(DocumentKind.Excel, doc.DocumentKind);
        Assert.Equal(".xlsx", doc.FileExtension);
        Assert.Equal(nameof(OpenSourceExcelParser), doc.ParserName);
        Assert.Equal(2, doc.Sections.Count);

        // Sheet 1: Simple table (with leading blank row/col trimmed)
        DocumentSection sheet1 = doc.Sections[0];
        Assert.Equal("Summary", sheet1.SheetName);
        TableBlock table1 = Assert.IsType<TableBlock>(Assert.Single(sheet1.Blocks));
        Assert.False(table1.HasMergedCells);
        Assert.Equal("Summary", table1.SheetName);
        Assert.Equal(3, table1.StartRowIndex);
        Assert.Equal(["Item", "Amount"], table1.Headers);
        Assert.Equal(3, table1.Rows.Count);
        Assert.Equal(["Revenue", "100"], table1.Rows[0]);
        Assert.Equal(["Total", "100"], table1.Rows[1]);
        Assert.Equal(["CustomFormula", "NameNotRecognized"], table1.Rows[2]);
        Assert.NotNull(table1.MarkdownRepresentation);
        Assert.Contains("| Item | Amount |", table1.MarkdownRepresentation, StringComparison.Ordinal);

        // Sheet 2: Merged cells + HTML table + expanded Headers/Rows
        DocumentSection sheet2 = doc.Sections[1];
        Assert.Equal("Breakdown", sheet2.SheetName);
        TableBlock table2 = Assert.IsType<TableBlock>(Assert.Single(sheet2.Blocks));
        Assert.True(table2.HasMergedCells);
        Assert.Equal("Breakdown", table2.SheetName);
        Assert.NotNull(table2.HtmlRepresentation);
        Assert.Contains("<thead>", table2.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", table2.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", table2.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Equal(["Region", "Sales", "Sales"], table2.Headers);
        Assert.Equal(["APAC", "Q1", "50"], table2.Rows[0]);
        Assert.Equal(["APAC", "Q2", "75"], table2.Rows[1]);
    }

    [Fact]
    public async Task ParseAsync_LegacyXlsWithNpoi_ExtractsVisibleSheetsMergedCellsAndCachedFormulas()
    {
        byte[] xlsBytes = CreateTestXls();
        using var stream = new MemoryStream(xlsBytes);
        var parser = new OpenSourceExcelParser();

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("legacy.xls"));

        Assert.Equal(DocumentKind.Excel, doc.DocumentKind);
        Assert.Equal(".xls", doc.FileExtension);
        Assert.Equal(2, doc.Sections.Count);

        DocumentSection sheet1 = doc.Sections[0];
        Assert.Equal("Sales", sheet1.SheetName);
        TableBlock table1 = Assert.IsType<TableBlock>(Assert.Single(sheet1.Blocks));
        Assert.False(table1.HasMergedCells);
        Assert.Equal(["Product", "Q1", "Q2", "Sum"], table1.Headers);
        Assert.Single(table1.Rows);
        Assert.Equal("Widget", table1.Rows[0][0]);
        Assert.Equal("30", table1.Rows[0][3]);

        DocumentSection sheet2 = doc.Sections[1];
        Assert.Equal("MergedXls", sheet2.SheetName);
        TableBlock table2 = Assert.IsType<TableBlock>(Assert.Single(sheet2.Blocks));
        Assert.True(table2.HasMergedCells);
        Assert.NotNull(table2.HtmlRepresentation);
        Assert.Contains("colspan=\"2\"", table2.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Equal(["Department", "Department"], table2.Headers);
        Assert.Equal(["Eng", "Backend"], table2.Rows[0]);
    }

    private static byte[] CreateTestXlsx()
    {
        using var workbook = new XLWorkbook();

        // Sheet 1: Starts at row 2, col 2 (row 1 & col 1 blank, row 4 blank)
        IXLWorksheet ws1 = workbook.Worksheets.Add("Summary");
        ws1.Cell(2, 2).Value = "Item";
        ws1.Cell(2, 3).Value = "Amount";
        ws1.Cell(3, 2).Value = "Revenue";
        ws1.Cell(3, 3).Value = 100;
        ws1.Cell(5, 2).Value = "Total";
        ws1.Cell(5, 3).FormulaA1 = "=C3";
        ws1.Cell(6, 2).Value = "CustomFormula";
        ws1.Cell(6, 3).FormulaA1 = "=NONEXISTENTFUNC(1,2)";

        // Hidden sheet (must be ignored)
        IXLWorksheet hidden = workbook.Worksheets.Add("InternalNotes");
        hidden.Cell(1, 1).Value = "Secret";
        hidden.Visibility = XLWorksheetVisibility.Hidden;

        // Sheet 2: Merged cells (B1:C1 horizontal merge, A2:A3 vertical merge)
        IXLWorksheet ws2 = workbook.Worksheets.Add("Breakdown");
        ws2.Cell(1, 1).Value = "Region";
        ws2.Cell(1, 2).Value = "Sales";
        ws2.Range(1, 2, 1, 3).Merge();

        ws2.Cell(2, 1).Value = "APAC";
        ws2.Range(2, 1, 3, 1).Merge();
        ws2.Cell(2, 2).Value = "Q1";
        ws2.Cell(2, 3).Value = 50;
        ws2.Cell(3, 2).Value = "Q2";
        ws2.Cell(3, 3).Value = 75;

        using var ms = new MemoryStream();
        workbook.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return ms.ToArray();
    }

    private static byte[] CreateTestXls()
    {
        using var workbook = new HSSFWorkbook();

        ISheet sheet1 = workbook.CreateSheet("Sales");
        IRow header = sheet1.CreateRow(0);
        header.CreateCell(0).SetCellValue("Product");
        header.CreateCell(1).SetCellValue("Q1");
        header.CreateCell(2).SetCellValue("Q2");
        header.CreateCell(3).SetCellValue("Sum");

        IRow row1 = sheet1.CreateRow(1);
        row1.CreateCell(0).SetCellValue("Widget");
        row1.CreateCell(1).SetCellValue(10);
        row1.CreateCell(2).SetCellValue(20);
        ICell sumCell = row1.CreateCell(3);
        sumCell.SetCellFormula("B2+C2");
        HSSFFormulaEvaluator.EvaluateAllFormulaCells(workbook);

        // Hidden sheet
        ISheet hiddenSheet = workbook.CreateSheet("HiddenXls");
        hiddenSheet.CreateRow(0).CreateCell(0).SetCellValue("DoNotRead");
        workbook.SetSheetVisibility(1, SheetVisibility.Hidden);

        // Merged sheet
        ISheet mergedSheet = workbook.CreateSheet("MergedXls");
        IRow mRow0 = mergedSheet.CreateRow(0);
        mRow0.CreateCell(0).SetCellValue("Department");
        mRow0.CreateCell(1);
        mergedSheet.AddMergedRegion(new CellRangeAddress(0, 0, 0, 1));

        IRow mRow1 = mergedSheet.CreateRow(1);
        mRow1.CreateCell(0).SetCellValue("Eng");
        mRow1.CreateCell(1).SetCellValue("Backend");

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        return ms.ToArray();
    }
}
