using System.Text;
using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Text.Tests;

public sealed class CsvParserTests
{
    static CsvParserTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public async Task ParseAsync_QuotedCommasEscapedQuotesAndMultilineCells_ParsesRfc4180TableBlock()
    {
        const string csv =
            "Name,Location,Notes\r\n" +
            "\"Alice\",\"Taipei, Taiwan\",\"Said \"\"Hello\"\"\"\r\n" +
            "\"Bob\",\"Kaohsiung\",\"Line 1\nLine 2 | Pipe\"\r\n";

        var parser = new CsvParser();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("contacts.csv"));

        Assert.Equal(DocumentKind.Text, doc.DocumentKind);
        Assert.Equal(".csv", doc.FileExtension);
        Assert.Equal(",", doc.Metadata["delimiter"]);
        Assert.Equal(nameof(CsvParser), doc.ParserName);

        DocumentSection section = Assert.Single(doc.Sections);
        TableBlock table = Assert.IsType<TableBlock>(Assert.Single(section.Blocks));

        Assert.Equal(["Name", "Location", "Notes"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(2, table.StartRowIndex);
        Assert.False(table.HasMergedCells);

        Assert.Equal("Alice", table.Rows[0][0]);
        Assert.Equal("Taipei, Taiwan", table.Rows[0][1]);
        Assert.Equal("Said \"Hello\"", table.Rows[0][2]);

        Assert.Equal("Bob", table.Rows[1][0]);
        Assert.Equal("Line 1\nLine 2 | Pipe", table.Rows[1][2]);

        Assert.NotNull(table.MarkdownRepresentation);
        Assert.Contains("| Name | Location | Notes |", table.MarkdownRepresentation);
        Assert.Contains("Line 1<br>Line 2 \\| Pipe", table.MarkdownRepresentation);
    }

    [Fact]
    public async Task ParseAsync_TabSeparatedContentInCsvFile_AutoDetectsTabDelimiter()
    {
        const string tsv =
            "Department\tQuarter\tRevenue\n" +
            "R&D\tQ1\t1,250,000\n" +
            "Sales\tQ1\t3,400,000\n";

        var parser = new CsvParser();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(tsv));

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("metrics.csv"));

        Assert.Equal("\\t", doc.Metadata["delimiter"]);
        DocumentSection section = Assert.Single(doc.Sections);
        TableBlock table = Assert.IsType<TableBlock>(Assert.Single(section.Blocks));

        Assert.Equal(["Department", "Quarter", "Revenue"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("1,250,000", table.Rows[0][2]);
        Assert.Equal("3,400,000", table.Rows[1][2]);
    }

    [Fact]
    public async Task ParseAsync_Big5CsvWithoutBom_DecodesTraditionalChineseCorrectly()
    {
        const string csv =
            "產品編號,產品名稱,類別,備註說明\n" +
            "P001,企業級文件解析引擎,軟體元件,支援繁體中文與表格解析\n" +
            "P002,智慧向量切片工具,軟體元件,自動保留表頭與章節路徑\n";

        Encoding big5 = Encoding.GetEncoding(950);
        byte[] bytes = big5.GetBytes(csv);

        var parser = new CsvParser();
        using var stream = new MemoryStream(bytes);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("products.csv"));

        Assert.Equal("big5", doc.Metadata["encoding"], ignoreCase: true);
        TableBlock table = Assert.IsType<TableBlock>(Assert.Single(Assert.Single(doc.Sections).Blocks));
        Assert.Equal(["產品編號", "產品名稱", "類別", "備註說明"], table.Headers);
        Assert.Equal("企業級文件解析引擎", table.Rows[0][1]);
        Assert.Equal("自動保留表頭與章節路徑", table.Rows[1][3]);
    }

    [Fact]
    public async Task ParseAsync_EmptyStream_ReturnsEmptySections()
    {
        var parser = new CsvParser();
        using var stream = new MemoryStream([]);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("empty.csv"));

        Assert.Empty(doc.Sections);
    }

    [Fact]
    public async Task ParseAsync_ExceedsMaxFileSizeLimit_ThrowsFileTooLarge()
    {
        byte[] payload = Encoding.UTF8.GetBytes("A,B,C\n1,2,3\n4,5,6\n");
        var parser = new CsvParser(new TextParserOptions { MaxFileSizeBytes = 10 });
        using var stream = new MemoryStream(payload);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => parser.ParseAsync(stream, new ParseRequest("large.csv")));

        Assert.Equal(LectioErrorCodes.FileTooLarge, ex.Code);
        Assert.False(ex.IsTransient);
        Assert.DoesNotContain("large.csv", ex.Message, StringComparison.Ordinal);
    }
}
