using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Lectio.Abstractions;
using NPOI.HSSF.Record.Crypto;
using NPOI.HSSF.UserModel;
using Xunit;

namespace Lectio.Parsers.OpenSource.Tests;

/// <summary>
/// Verifies how the open-source parsers classify encrypted, protected-but-readable, and damaged inputs.
/// Samples are generated at test time.
/// </summary>
public sealed class OpenSourceParseErrorTests
{
    private const string Secret = "unit-test-secret";

    private static readonly byte[] Garbage = Enumerable.Range(0, 3000).Select(static i => (byte)(i * 31 % 251)).ToArray();

    public static TheoryData<string> OoxmlFormats => ["docx", "xlsx", "pptx"];

    public static TheoryData<string> AllFormats => ["docx", "xlsx", "xls", "pptx", "pdf"];

    [Theory]
    [MemberData(nameof(OoxmlFormats))]
    public async Task ParseAsync_EncryptedOoxmlWithoutPassword_ThrowsPasswordProtected(string format)
    {
        byte[] encrypted = ErrorSamples.EncryptOoxml(CreateValid(format), Secret);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => ParseAsync(format, encrypted, password: null));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
    }

    [Theory]
    [MemberData(nameof(OoxmlFormats))]
    public async Task ParseAsync_EncryptedOoxmlWithPassword_ThrowsPasswordProtectedNotCorrupted(string format)
    {
        byte[] encrypted = ErrorSamples.EncryptOoxml(CreateValid(format), Secret);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => ParseAsync(format, encrypted, Secret));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-password")]
    public async Task ParseAsync_EncryptedXls_ThrowsPasswordProtected(string? password)
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync("xls", CreateEncryptedXls(), password));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
    }

    [Fact]
    public async Task ParseAsync_EncryptedXlsWithCorrectPassword_Parses()
    {
        ParsedDocument doc = await ParseAsync("xls", CreateEncryptedXls(), Secret);

        Assert.NotEmpty(doc.Sections);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-password")]
    public async Task ParseAsync_EncryptedPdf_ThrowsPasswordProtected(string? password)
    {
        byte[] pdf = ErrorSamples.CreateEncryptedPdf(Secret, "classified text");

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => ParseAsync("pdf", pdf, password));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
    }

    [Fact]
    public async Task ParseAsync_EncryptedPdfWithCorrectPassword_Parses()
    {
        byte[] pdf = ErrorSamples.CreateEncryptedPdf(Secret, "classified text");

        ParsedDocument doc = await ParseAsync("pdf", pdf, Secret);

        Assert.Contains("classified text", doc.Sections.SelectMany(static s => s.Blocks).OfType<ParagraphBlock>().First().Text, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public async Task ParseAsync_GarbageBytes_ThrowsCorruptedFile(string format)
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => ParseAsync(format, Garbage, password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public async Task ParseAsync_TruncatedFile_ThrowsCorruptedFile(string format)
    {
        byte[] valid = CreateValid(format);
        byte[] truncated = valid.AsSpan(0, format == "pdf" ? 200 : valid.Length / 2).ToArray();

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => ParseAsync(format, truncated, password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Fact]
    public async Task ParseAsync_WordPackageParsedAsPowerPoint_ThrowsCorruptedFile()
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync("pptx", CreateValid("docx"), password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Fact]
    public async Task ParseAsync_XlsxContentNamedXls_ThrowsCorruptedFile()
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync("xls", CreateValid("xlsx"), password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Fact]
    public async Task ParseAsync_XlsxWithSheetAndWorkbookProtection_StillParses()
    {
        byte[] bytes;
        using (var workbook = new XLWorkbook())
        {
            IXLWorksheet sheet = workbook.AddWorksheet("Locked");
            sheet.Cell(1, 1).Value = "Metric";
            sheet.Cell(2, 1).Value = "Visible";
            sheet.Protect("sheet-password");
            workbook.Protect("workbook-password");
            using var ms = new MemoryStream();
            workbook.SaveAs(ms);
            bytes = ms.ToArray();
        }

        ParsedDocument doc = await ParseAsync("xlsx", bytes, password: null);

        TableBlock table = Assert.Single(doc.Sections.SelectMany(static s => s.Blocks).OfType<TableBlock>());
        Assert.Contains(table.Rows, row => row.Contains("Visible"));
    }

    [Fact]
    public async Task ParseAsync_XlsWithSheetProtection_StillParses()
    {
        byte[] bytes;
        using (var workbook = new HSSFWorkbook())
        {
            NPOI.SS.UserModel.ISheet sheet = workbook.CreateSheet("Locked");
            sheet.CreateRow(0).CreateCell(0).SetCellValue("Metric");
            sheet.CreateRow(1).CreateCell(0).SetCellValue("Visible");
            sheet.ProtectSheet("sheet-password");
            using var ms = new MemoryStream();
            workbook.Write(ms, true);
            bytes = ms.ToArray();
        }

        ParsedDocument doc = await ParseAsync("xls", bytes, password: null);

        TableBlock table = Assert.Single(doc.Sections.SelectMany(static s => s.Blocks).OfType<TableBlock>());
        Assert.Contains(table.Rows, row => row.Contains("Visible"));
    }

    [Fact]
    public async Task ParseAsync_PdfWithEmptyUserPassword_StillParses()
    {
        byte[] pdf = ErrorSamples.CreateEncryptedPdf(string.Empty, "owner restricted text");

        ParsedDocument doc = await ParseAsync("pdf", pdf, password: null);

        Assert.NotEmpty(doc.Sections);
    }

    [Theory]
    [InlineData("a.docx")]
    [InlineData("a.xlsx")]
    [InlineData("a.xls")]
    [InlineData("a.pptx")]
    public async Task ParseAsync_OversizedInput_ThrowsFileTooLarge(string fileName)
    {
        IDocumentParser parser = GetParser(Path.GetExtension(fileName).TrimStart('.'));

        using var stream = new MemoryStream(Garbage);
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            parser.ParseAsync(stream, new ParseRequest(fileName) { MaxFileSizeBytes = 100 }));

        Assert.Equal(LectioErrorCodes.FileTooLarge, ex.Code);
    }

    private static void AssertCode(LectioException ex, string code)
    {
        Assert.Equal(code, ex.Code);
        Assert.Equal(LectioStage.Parsing, ex.Stage);
        Assert.False(ex.IsTransient);
        Assert.DoesNotContain(Secret, ex.Message, StringComparison.Ordinal);
    }

    private static IDocumentParser GetParser(string format) => format switch
    {
        "docx" => new OpenXmlWordParser(),
        "xlsx" or "xls" => new OpenSourceExcelParser(),
        "pptx" => new OpenXmlPowerPointParser(),
        _ => new OpenSourcePdfParser(),
    };

    private static Task<ParsedDocument> ParseAsync(string format, byte[] bytes, string? password) =>
        GetParser(format).ParseAsync(new MemoryStream(bytes), new ParseRequest($"sample.{format}") { Password = password });

    private static byte[] CreateEncryptedXls()
    {
        using var workbook = new HSSFWorkbook();
        workbook.CreateSheet("Data").CreateRow(0).CreateCell(0).SetCellValue("secret cell");
        try
        {
            Biff8EncryptionKey.CurrentUserPassword = Secret;
            using var ms = new MemoryStream();
            workbook.Write(ms, true);
            return ms.ToArray();
        }
        finally
        {
            Biff8EncryptionKey.CurrentUserPassword = null;
        }
    }

    private static byte[] CreateValid(string format)
    {
        using var ms = new MemoryStream();
        switch (format)
        {
            case "docx":
                using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
                {
                    MainDocumentPart main = doc.AddMainDocumentPart();
                    main.Document = new DocumentFormat.OpenXml.Wordprocessing.Document(
                        new Body(new Paragraph(new Run(new Text("sample paragraph")))));
                    main.Document.Save();
                }

                break;

            case "pptx":
                using (var presentation = PresentationDocument.Create(ms, PresentationDocumentType.Presentation))
                {
                    PresentationPart part = presentation.AddPresentationPart();
                    part.Presentation = new DocumentFormat.OpenXml.Presentation.Presentation(new DocumentFormat.OpenXml.Presentation.SlideIdList());
                    part.Presentation.Save();
                }

                break;

            case "xlsx":
                using (var workbook = new XLWorkbook())
                {
                    workbook.AddWorksheet("Data").Cell(1, 1).Value = "sample";
                    workbook.SaveAs(ms);
                }

                break;

            case "xls":
                using (var workbook = new HSSFWorkbook())
                {
                    workbook.CreateSheet("Data").CreateRow(0).CreateCell(0).SetCellValue("sample");
                    workbook.Write(ms, true);
                }

                break;

            default:
                return ErrorSamples.CreateEncryptedPdf(string.Empty, "sample pdf text");
        }

        return ms.ToArray();
    }
}
