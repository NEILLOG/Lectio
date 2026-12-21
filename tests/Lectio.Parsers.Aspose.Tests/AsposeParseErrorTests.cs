using CellsWorkbook = Aspose.Cells.Workbook;
using WordsDocument = Aspose.Words.Document;
using WordsDocumentBuilder = Aspose.Words.DocumentBuilder;
using Aspose.Pdf.Text;
using Aspose.Slides;
using Lectio.Abstractions;
using Xunit;
using PdfDocument = Aspose.Pdf.Document;

namespace Lectio.Parsers.Aspose.Tests;

/// <summary>
/// Verifies how the Aspose parsers classify encrypted, protected-but-readable, and damaged inputs.
/// Samples are generated at test time.
/// </summary>
[Collection("AsposeGlobalState")]
public sealed class AsposeParseErrorTests
{
    private const string Secret = "unit-test-secret";

    private static readonly byte[] Garbage = Enumerable.Range(0, 3000).Select(static i => (byte)(i * 31 % 251)).ToArray();

    public static TheoryData<string> Formats => ["word", "excel", "powerpoint", "pdf"];

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task ParseAsync_EncryptedWithoutPassword_ThrowsPasswordProtected(string format)
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync(format, CreateEncrypted(format), password: null));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
        Assert.NotNull(ex.InnerException);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task ParseAsync_EncryptedWithWrongPassword_ThrowsPasswordProtected(string format)
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync(format, CreateEncrypted(format), password: "not-the-password"));

        AssertCode(ex, LectioErrorCodes.PasswordProtected);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task ParseAsync_EncryptedWithCorrectPassword_Parses(string format)
    {
        ParsedDocument doc = await ParseAsync(format, CreateEncrypted(format), Secret);

        Assert.NotEmpty(doc.Sections);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task ParseAsync_GarbageBytes_ThrowsCorruptedFile(string format)
    {
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync(format, Garbage, password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task ParseAsync_TruncatedFile_ThrowsCorruptedFile(string format)
    {
        byte[] valid = CreatePlain(format);
        byte[] truncated = valid.AsSpan(0, valid.Length / 2).ToArray();

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync(format, truncated, password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Fact]
    public async Task ParseAsync_ExcelCorruptZipContainer_ThrowsCorruptedFile()
    {
        byte[] zipHeaderOnly = [0x50, 0x4B, 3, 4, .. Garbage];

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() =>
            ParseAsync("excel", zipHeaderOnly, password: null));

        AssertCode(ex, LectioErrorCodes.CorruptedFile);
    }

    [Fact]
    public async Task ParseAsync_WordReadOnlyProtection_StillParses()
    {
        var document = new WordsDocument();
        new WordsDocumentBuilder(document).Writeln("readable despite editing restrictions");
        document.Protect(global::Aspose.Words.ProtectionType.ReadOnly, "editing-password");
        using var ms = new MemoryStream();
        document.Save(ms, global::Aspose.Words.SaveFormat.Docx);

        ParsedDocument doc = await ParseAsync("word", ms.ToArray(), password: null);

        Assert.Contains(
            doc.Sections.SelectMany(static s => s.Blocks).OfType<ParagraphBlock>(),
            p => p.Text.Contains("readable despite", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseAsync_ExcelSheetAndStructureProtection_StillParses()
    {
        using var workbook = new CellsWorkbook();
        workbook.Worksheets[0].Cells[0, 0].PutValue("Metric");
        workbook.Worksheets[0].Cells[1, 0].PutValue("Visible");
        workbook.Worksheets[0].Protect(global::Aspose.Cells.ProtectionType.All, "sheet-password", null);
        workbook.Protect(global::Aspose.Cells.ProtectionType.Structure, "workbook-password");
        using var ms = new MemoryStream();
        workbook.Save(ms, global::Aspose.Cells.SaveFormat.Xlsx);

        ParsedDocument doc = await ParseAsync("excel", ms.ToArray(), password: null);

        TableBlock table = Assert.Single(doc.Sections.SelectMany(static s => s.Blocks).OfType<TableBlock>());
        Assert.Contains(table.Rows, row => row.Contains("Visible"));
    }

    [Fact]
    public async Task ParseAsync_ExcelWriteProtection_StillParses()
    {
        using var workbook = new CellsWorkbook();
        workbook.Worksheets[0].Cells[0, 0].PutValue("Metric");
        workbook.Worksheets[0].Cells[1, 0].PutValue("Visible");
        workbook.Settings.WriteProtection.Password = "write-password";
        using var ms = new MemoryStream();
        workbook.Save(ms, global::Aspose.Cells.SaveFormat.Xlsx);

        ParsedDocument doc = await ParseAsync("excel", ms.ToArray(), password: null);

        Assert.NotEmpty(doc.Sections);
    }

    [Fact]
    public async Task ParseAsync_PdfOwnerPasswordOnly_StillParses()
    {
        using var pdf = new PdfDocument();
        pdf.Pages.Add().Paragraphs.Add(new TextFragment("owner restricted but readable"));
        pdf.Encrypt(string.Empty, "owner-password", global::Aspose.Pdf.Permissions.PrintDocument, global::Aspose.Pdf.CryptoAlgorithm.AESx128);
        using var ms = new MemoryStream();
        pdf.Save(ms);

        ParsedDocument doc = await ParseAsync("pdf", ms.ToArray(), password: null);

        Assert.Contains(
            doc.Sections.SelectMany(static s => s.Blocks).OfType<ParagraphBlock>(),
            p => p.Text.Contains("owner restricted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseAsync_PowerPointWriteProtection_StillParses()
    {
        using var presentation = new Presentation();
        presentation.ProtectionManager.SetWriteProtection("write-password");
        using var ms = new MemoryStream();
        presentation.Save(ms, global::Aspose.Slides.Export.SaveFormat.Pptx);

        ParsedDocument doc = await ParseAsync("powerpoint", ms.ToArray(), password: null);

        Assert.NotEmpty(doc.Sections);
    }

    [Theory]
    [InlineData("a.docx")]
    [InlineData("a.xlsx")]
    [InlineData("a.pptx")]
    [InlineData("a.pdf")]
    public async Task ParseAsync_OversizedInput_ThrowsFileTooLarge(string fileName)
    {
        IDocumentParser parser = fileName switch
        {
            "a.docx" => new AsposeWordParser(),
            "a.xlsx" => new AsposeExcelParser(),
            "a.pptx" => new AsposePowerPointParser(),
            _ => new AsposePdfParser(),
        };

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
    }

    private static Task<ParsedDocument> ParseAsync(string format, byte[] bytes, string? password)
    {
        (IDocumentParser parser, string fileName) = format switch
        {
            "word" => ((IDocumentParser)new AsposeWordParser(), "sample.docx"),
            "excel" => (new AsposeExcelParser(), "sample.xlsx"),
            "powerpoint" => (new AsposePowerPointParser(), "sample.pptx"),
            _ => (new AsposePdfParser(), "sample.pdf"),
        };

        return parser.ParseAsync(new MemoryStream(bytes), new ParseRequest(fileName) { Password = password });
    }

    private static byte[] CreatePlain(string format) => Create(format, encrypt: false);

    private static byte[] CreateEncrypted(string format) => Create(format, encrypt: true);

    private static byte[] Create(string format, bool encrypt)
    {
        using var ms = new MemoryStream();
        switch (format)
        {
            case "word":
            {
                var document = new WordsDocument();
                new WordsDocumentBuilder(document).Writeln("Encrypted word content for classification tests.");
                document.Save(ms, new global::Aspose.Words.Saving.OoxmlSaveOptions(global::Aspose.Words.SaveFormat.Docx) { Password = encrypt ? Secret : null });
                break;
            }

            case "excel":
            {
                using var workbook = new CellsWorkbook();
                workbook.Worksheets[0].Cells[0, 0].PutValue("Metric");
                workbook.Worksheets[0].Cells[1, 0].PutValue("Value");
                if (encrypt)
                {
                    workbook.Settings.Password = Secret;
                }

                workbook.Save(ms, global::Aspose.Cells.SaveFormat.Xlsx);
                break;
            }

            case "powerpoint":
            {
                using var presentation = new Presentation();
                if (encrypt)
                {
                    presentation.ProtectionManager.Encrypt(Secret);
                }

                presentation.Save(ms, global::Aspose.Slides.Export.SaveFormat.Pptx);
                break;
            }

            default:
            {
                using var pdf = new PdfDocument();
                pdf.Pages.Add().Paragraphs.Add(new TextFragment("Encrypted pdf content for classification tests."));
                if (encrypt)
                {
                    pdf.Encrypt(Secret, "owner-" + Secret, global::Aspose.Pdf.Permissions.PrintDocument, global::Aspose.Pdf.CryptoAlgorithm.AESx128);
                }

                pdf.Save(ms);
                break;
            }
        }

        return ms.ToArray();
    }
}
