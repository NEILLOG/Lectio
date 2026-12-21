using Aspose.Cells;
using Aspose.Cells.Charts;
using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Aspose.Tests;

[Collection("AsposeGlobalState")]
public sealed class AsposeExcelParserTests
{
    [Fact]
    public async Task ParseAsync_WorkbookWithFormulasMergedCellsHiddenSheetEvalSheetAndChart_ExtractsAndRendersPng()
    {
        byte[] xlsxBytes = CreateComplexWorkbook(SaveFormat.Xlsx);

        var parser = new AsposeExcelParser();
        using var stream = new MemoryStream(xlsxBytes);
        var request = new ParseRequest("financials.xlsx")
        {
            CalculateFormulas = true,
            Metadata = new Dictionary<string, string> { ["quarter"] = "Q4" },
        };

        ParsedDocument doc = await parser.ParseAsync(stream, request);

        Assert.Equal(DocumentKind.Excel, doc.DocumentKind);
        Assert.Equal(".xlsx", doc.FileExtension);
        Assert.Equal(nameof(AsposeExcelParser), doc.ParserName);
        Assert.Equal("Q4", doc.Metadata["quarter"]);
        Assert.Contains(doc.Warnings, w => w.Contains("Evaluation Mode", StringComparison.OrdinalIgnoreCase));

        // Evaluation Warning & hidden sheets must be filtered automatically.
        Assert.DoesNotContain(doc.Sections, s => string.Equals(s.SheetName, "Evaluation Warning", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(doc.Sections, s => string.Equals(s.SheetName, "HiddenSheet", StringComparison.OrdinalIgnoreCase));

        // Revenue sheet: simple table with calculated SUM formula + chart ImageBlock
        DocumentSection revenueSection = Assert.Single(doc.Sections, s => s.SheetName == "Revenue");
        TableBlock revenueTable = Assert.Single(revenueSection.Blocks.OfType<TableBlock>());
        Assert.False(revenueTable.HasMergedCells);
        Assert.Equal("Revenue", revenueTable.SheetName);
        Assert.Equal(2, revenueTable.StartRowIndex);
        Assert.Equal(["產品", "營收"], revenueTable.Headers);
        Assert.Equal(3, revenueTable.Rows.Count);
        Assert.Equal(["Total", "300"], revenueTable.Rows[2]);
        Assert.NotNull(revenueTable.MarkdownRepresentation);

        ImageBlock chartBlock = Assert.Single(revenueSection.Blocks.OfType<ImageBlock>());
        Assert.Equal("image/png", chartBlock.MimeType);
        Assert.Equal("季度營收長條圖", chartBlock.Caption);
        Assert.True(chartBlock.RequiresVisionAnalysis);
        Assert.Equal(VisionTaskType.ChartSummary, chartBlock.VisionTaskType);
        Assert.NotNull(chartBlock.ImageBytesProvider);

        ReadOnlyMemory<byte> chartPng = await chartBlock.ImageBytesProvider!(CancellationToken.None);
        PngTestHelper.AssertValidPng(chartPng);

        // MergedSummary sheet: merged cells -> HTML <table> with thead, colspan, rowspan
        DocumentSection mergedSection = Assert.Single(doc.Sections, s => s.SheetName == "MergedSummary");
        TableBlock mergedTable = Assert.Single(mergedSection.Blocks.OfType<TableBlock>());
        Assert.True(mergedTable.HasMergedCells);
        Assert.Equal("MergedSummary", mergedTable.SheetName);
        Assert.NotNull(mergedTable.HtmlRepresentation);
        Assert.Contains("<thead>", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("rowspan=\"2\"", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
        Assert.Contains("業務區域", mergedTable.HtmlRepresentation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".xls", SaveFormat.Excel97To2003)]
    [InlineData(".ods", SaveFormat.Ods)]
    public async Task ParseAsync_LegacyXlsAndOdsFormats_ParsesVisibleWorksheets(string extension, SaveFormat saveFormat)
    {
        using var workbook = new Workbook();
        Worksheet sheet = workbook.Worksheets[0];
        sheet.Name = "Data";
        sheet.Cells[0, 0].PutValue("項目");
        sheet.Cells[0, 1].PutValue("數值");
        sheet.Cells[1, 0].PutValue("A");
        sheet.Cells[1, 1].PutValue(42);

        using var ms = new MemoryStream();
        workbook.Save(ms, saveFormat);
        ms.Position = 0;

        var parser = new AsposeExcelParser();
        ParsedDocument doc = await parser.ParseAsync(ms, new ParseRequest($"legacy{extension}"));

        Assert.Equal(DocumentKind.Excel, doc.DocumentKind);
        Assert.Equal(extension, doc.FileExtension);
        DocumentSection section = Assert.Single(doc.Sections, s => s.SheetName == "Data");
        TableBlock table = Assert.Single(section.Blocks.OfType<TableBlock>());
        Assert.Equal(["項目", "數值"], table.Headers);
        Assert.Equal([["A", "42"]], table.Rows);
    }

    [Fact]
    public async Task ParseAsync_PasswordProtectedWorkbook_SucceedsWithPasswordAndThrowsOnWrongPassword()
    {
        using var workbook = new Workbook();
        workbook.Worksheets[0].Name = "Confidential";
        workbook.Worksheets[0].Cells[0, 0].PutValue("Metric");
        workbook.Worksheets[0].Cells[0, 1].PutValue("Value");
        workbook.Worksheets[0].Cells[1, 0].PutValue("EBITDA");
        workbook.Worksheets[0].Cells[1, 1].PutValue(999);
        workbook.Settings.Password = "cells-secret";

        using var ms = new MemoryStream();
        workbook.Save(ms, SaveFormat.Xlsx);

        var parser = new AsposeExcelParser();

        ms.Position = 0;
        ParsedDocument doc = await parser.ParseAsync(ms, new ParseRequest("locked.xlsx") { Password = "cells-secret" });
        DocumentSection section = Assert.Single(doc.Sections, s => s.SheetName == "Confidential");
        TableBlock table = Assert.Single(section.Blocks.OfType<TableBlock>());
        Assert.Contains(["EBITDA", "999"], table.Rows);

        ms.Position = 0;
        LectioException wrongPassword = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(ms, new ParseRequest("locked.xlsx") { Password = "wrong" }));
        Assert.Equal(LectioErrorCodes.PasswordProtected, wrongPassword.Code);
        Assert.IsAssignableFrom<Exception>(wrongPassword.InnerException);
    }

    private static byte[] CreateComplexWorkbook(SaveFormat saveFormat)
    {
        using var workbook = new Workbook();
        workbook.BuiltInDocumentProperties.Title = "Financial Report";
        workbook.BuiltInDocumentProperties.Author = "Finance Team";

        // Sheet 1: Revenue + formula + chart
        Worksheet revenue = workbook.Worksheets[0];
        revenue.Name = "Revenue";
        revenue.Cells["A1"].PutValue("產品");
        revenue.Cells["B1"].PutValue("營收");
        revenue.Cells["A2"].PutValue("Product A");
        revenue.Cells["B2"].PutValue(100);
        revenue.Cells["A3"].PutValue("Product B");
        revenue.Cells["B3"].PutValue(200);
        revenue.Cells["A4"].PutValue("Total");
        revenue.Cells["B4"].Formula = "=SUM(B2:B3)";

        int chartIndex = revenue.Charts.Add(ChartType.Column, 6, 0, 20, 6);
        Chart chart = revenue.Charts[chartIndex];
        chart.Title.Text = "季度營收長條圖";
        chart.NSeries.Add("B2:B3", true);
        chart.NSeries.CategoryData = "A2:A3";

        // Sheet 2: Merged cells
        Worksheet merged = workbook.Worksheets.Add("MergedSummary");
        merged.Cells["A1"].PutValue("業務區域");
        merged.Cells["B1"].PutValue("年度指標");
        merged.Cells.Merge(0, 1, 1, 2); // B1:C1 colspan=2
        merged.Cells["A2"].PutValue("亞太區");
        merged.Cells["B2"].PutValue("120");
        merged.Cells["C2"].PutValue("15%");
        merged.Cells["B3"].PutValue("150");
        merged.Cells["C3"].PutValue("22%");
        merged.Cells.Merge(1, 0, 2, 1); // A2:A3 rowspan=2

        // Sheet 3: Hidden sheet (must be skipped)
        Worksheet hidden = workbook.Worksheets.Add("HiddenSheet");
        hidden.Cells["A1"].PutValue("Secret");
        hidden.IsVisible = false;

        // Sheet 4: Explicit Evaluation Warning worksheet (also added by Eval Mode on save, verifies filter)
        Worksheet eval = workbook.Worksheets.Add("Evaluation Warning");
        eval.Cells["A1"].PutValue("Evaluation Only. Created with Aspose.Cells for .NET.");

        using var ms = new MemoryStream();
        workbook.Save(ms, saveFormat);
        return ms.ToArray();
    }
}
