using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SkiaSharp;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using P = DocumentFormat.OpenXml.Presentation;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Lectio.Integration.Tests;

/// <summary>
/// Reproducible generator for sanitized synthetic golden test fixtures stored in <c>tests/fixtures/</c>.
/// </summary>
public static class GoldenFixtureGenerator
{
    public const string ExcelFileName = "complex_excel.xlsx";
    public const string WordFileName = "structured_word.docx";
    public const string PowerPointFileName = "architecture_deck.pptx";
    public const string Big5TextFileName = "sample_big5.txt";
    public const string MultiPagePdfFileName = "sample_multi_page.pdf";

    public static readonly IReadOnlyList<string> AllFixtureFileNames =
    [
        ExcelFileName,
        WordFileName,
        PowerPointFileName,
        Big5TextFileName,
        MultiPagePdfFileName,
    ];

    static GoldenFixtureGenerator()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// Ensures all five golden fixture files exist in <paramref name="fixturesDirectory"/>,
    /// generating any missing file deterministically.
    /// </summary>
    public static void EnsureFixturesExist(string fixturesDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixturesDirectory);
        Directory.CreateDirectory(fixturesDirectory);

        EnsureFile(Path.Combine(fixturesDirectory, ExcelFileName), CreateComplexExcelBytes);
        EnsureFile(Path.Combine(fixturesDirectory, WordFileName), CreateStructuredWordBytes);
        EnsureFile(Path.Combine(fixturesDirectory, PowerPointFileName), CreateArchitectureDeckBytes);
        EnsureFile(Path.Combine(fixturesDirectory, Big5TextFileName), CreateBig5TextBytes);
        EnsureFile(Path.Combine(fixturesDirectory, MultiPagePdfFileName), CreateMultiPagePdfBytes);
    }

    /// <summary>
    /// Generates (or overwrites) all five golden fixture files in <paramref name="fixturesDirectory"/>.
    /// </summary>
    public static void GenerateAll(string fixturesDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixturesDirectory);
        Directory.CreateDirectory(fixturesDirectory);

        File.WriteAllBytes(Path.Combine(fixturesDirectory, ExcelFileName), CreateComplexExcelBytes());
        File.WriteAllBytes(Path.Combine(fixturesDirectory, WordFileName), CreateStructuredWordBytes());
        File.WriteAllBytes(Path.Combine(fixturesDirectory, PowerPointFileName), CreateArchitectureDeckBytes());
        File.WriteAllBytes(Path.Combine(fixturesDirectory, Big5TextFileName), CreateBig5TextBytes());
        File.WriteAllBytes(Path.Combine(fixturesDirectory, MultiPagePdfFileName), CreateMultiPagePdfBytes());
    }

    /// <summary>
    /// Resolves the repository <c>tests/fixtures</c> directory when available, falling back to the build output <c>fixtures</c> folder.
    /// </summary>
    public static string ResolveFixturesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        string outputFixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(outputFixtures);
        return outputFixtures;
    }

    private static void EnsureFile(string path, Func<byte[]> contentFactory)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            File.WriteAllBytes(path, contentFactory());
        }
    }

    public static byte[] CreateComplexExcelBytes()
    {
        using var workbook = new XLWorkbook();
        workbook.Properties.Title = "Synthetic Department Revenue Report";
        workbook.Properties.Author = "Lectio Synthetic Fixture Generator";

        // Sheet 1: 57 data rows (1 header row + 56 detail rows + 1 SUM total row)
        IXLWorksheet revenueSheet = workbook.Worksheets.Add("RevenueData");
        revenueSheet.Cell(1, 1).Value = "DeptCode";
        revenueSheet.Cell(1, 2).Value = "Department";
        revenueSheet.Cell(1, 3).Value = "Region";
        revenueSheet.Cell(1, 4).Value = "Quarter";
        revenueSheet.Cell(1, 5).Value = "RevenueUSD";
        revenueSheet.Cell(1, 6).Value = "Notes";

        string[] departments =
        [
            "雲端平台部 (Cloud Platform)",
            "AI 研究中心 (AI Research)",
            "企業資安部 (Security Ops)",
            "數據工程部 (Data Engineering)",
        ];
        string[] regions = ["APAC", "EMEA", "AMER"];
        string[] quarters = ["2026-Q1", "2026-Q2", "2026-Q3", "2026-Q4"];

        for (int i = 1; i <= 56; i++)
        {
            int row = i + 1; // Rows 2..57
            revenueSheet.Cell(row, 1).Value = $"D-{i:000}";
            revenueSheet.Cell(row, 2).Value = departments[(i - 1) % departments.Length];
            revenueSheet.Cell(row, 3).Value = regions[(i - 1) % regions.Length];
            revenueSheet.Cell(row, 4).Value = quarters[(i - 1) % quarters.Length];
            revenueSheet.Cell(row, 5).Value = 10000 + (i * 500);
            revenueSheet.Cell(row, 6).Value =
                $"Synthetic sanitized revenue entry #{i:00} verifying header injection and continuous row tracking.";
        }

        // Row 58: Consolidated SUM formula
        revenueSheet.Cell(58, 1).Value = "TOTAL";
        revenueSheet.Cell(58, 2).Value = "All Departments";
        revenueSheet.Cell(58, 3).Value = "Global";
        revenueSheet.Cell(58, 4).Value = "2026-FY";
        revenueSheet.Cell(58, 5).FormulaA1 = "=SUM(E2:E57)";
        revenueSheet.Cell(58, 6).Value = "Consolidated synthetic annual revenue across 56 entries.";

        // Sheet 2: Multi-span merged matrix (colspan=2 & rowspan=2)
        IXLWorksheet mergedSheet = workbook.Worksheets.Add("MergedMatrix");
        mergedSheet.Cell(1, 1).Value = "Business Unit";
        mergedSheet.Cell(1, 2).Value = "Quarterly Performance";
        mergedSheet.Range(1, 2, 1, 3).Merge();

        mergedSheet.Cell(2, 1).Value = "亞太區 APAC";
        mergedSheet.Range(2, 1, 3, 1).Merge();
        mergedSheet.Cell(2, 2).Value = "Q1";
        mergedSheet.Cell(2, 3).Value = 125000;
        mergedSheet.Cell(3, 2).Value = "Q2";
        mergedSheet.Cell(3, 3).Value = 148000;

        mergedSheet.Cell(4, 1).Value = "歐洲區 EMEA";
        mergedSheet.Cell(4, 2).Value = "Q1";
        mergedSheet.Cell(4, 3).Value = 98000;

        // Sheet 3: Hidden sheet (must be ignored by both parsers)
        IXLWorksheet hiddenSheet = workbook.Worksheets.Add("InternalScratch");
        hiddenSheet.Cell(1, 1).Value = "Hidden scratch note that should not appear in parsed sections.";
        hiddenSheet.Visibility = XLWorksheetVisibility.Hidden;

        using var ms = new MemoryStream();
        workbook.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return ms.ToArray();
    }

    public static byte[] CreateStructuredWordBytes()
    {
        byte[] diagramPng = CreateDiagramPng(220, 120, "Lectio Pipeline");

        using var ms = new MemoryStream();
        using (WordprocessingDocument doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, autoSave: true))
        {
            doc.PackageProperties.Title = "Lectio Structured Architecture Specification";
            doc.PackageProperties.Creator = "Lectio Synthetic Fixture Generator";

            MainDocumentPart mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body());
            Body body = mainPart.Document.Body!;

            // Styles for Heading1, Heading2, Heading3
            StyleDefinitionsPart stylePart = mainPart.AddNewPart<StyleDefinitionsPart>();
            stylePart.Styles = new Styles(
                new Style(
                    new StyleName { Val = "heading 1" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 0 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading1",
                },
                new Style(
                    new StyleName { Val = "heading 2" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 1 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading2",
                },
                new Style(
                    new StyleName { Val = "heading 3" },
                    new StyleParagraphProperties(new OutlineLevel { Val = 2 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading3",
                });

            // Numbering definitions so both OpenXML and Aspose recognize list items cleanly
            NumberingDefinitionsPart numberingPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
            numberingPart.Numbering = new Numbering(
                new AbstractNum(
                    new Level(
                        new StartNumberingValue { Val = 1 },
                        new NumberingFormat { Val = NumberFormatValues.Bullet },
                        new LevelText { Val = "•" })
                    { LevelIndex = 0 })
                { AbstractNumberId = 1 },
                new NumberingInstance(
                    new AbstractNumId { Val = 1 })
                { NumberID = 1 });

            // Heading 1
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                new Run(new Text("1. 系統架構總覽 Architecture Overview"))));

            body.AppendChild(new Paragraph(
                new Run(new Text("Lectio 是一套跨平台 .NET 10 文件解析與結構感知切片元件庫，支援中英文混排與企業知識庫匯入。"))));

            body.AppendChild(CreateListItemParagraph("支援 OpenSource（MIT / Apache-2.0）與 Aspose 雙解析引擎"));
            body.AppendChild(CreateListItemParagraph("Support structure-aware chunking with hierarchical heading paths"));

            // Simple table
            body.AppendChild(new Table(
                new TableRow(
                    new TableRowProperties(new TableHeader()),
                    CreateWordCell("Component"),
                    CreateWordCell("Role"),
                    CreateWordCell("License")),
                new TableRow(
                    CreateWordCell("Lectio.Parsers.OpenSource"),
                    CreateWordCell("Open-Source Document Parsing"),
                    CreateWordCell("MIT / Apache-2.0")),
                new TableRow(
                    CreateWordCell("Lectio.Chunking"),
                    CreateWordCell("Structure-Aware RAG Chunking"),
                    CreateWordCell("MIT"))));

            // Heading 2
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading2" }),
                new Run(new Text("1.1 表格與資料處理 Data Pipeline"))));

            body.AppendChild(new Paragraph(
                new Run(new Text("針對跨欄與跨列合併的複雜表格，系統會保留 HTML table 結構與 thead 表頭資訊。"))));

            // Merged-cell table (colspan=2 & rowspan=2)
            body.AppendChild(new Table(
                new TableRow(
                    new TableRowProperties(new TableHeader()),
                    CreateWordCell("區域指標 Regional Metrics", gridSpan: 2),
                    CreateWordCell("目標值 Target")),
                new TableRow(
                    CreateWordCell("亞太區 APAC", verticalMerge: MergedCellValues.Restart),
                    CreateWordCell("P99 延遲"),
                    CreateWordCell("< 120ms")),
                new TableRow(
                    CreateWordCell(string.Empty, verticalMerge: MergedCellValues.Continue),
                    CreateWordCell("檢索召回率"),
                    CreateWordCell("> 95%"))));

            // Heading 3
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading3" }),
                new Run(new Text("1.1.1 視覺與切片整合 Vision Integration"))));

            body.AppendChild(new Paragraph(
                new Run(new Text("針對圖片與架構示意圖，管線可延遲呼叫 VLM 模型萃取語意描述並融合至對應切片。"))));

            body.AppendChild(CreateListItemParagraph("併發限流機制保護 GPU 推論服務穩定運作"));

            ImagePart imagePart = mainPart.AddImagePart(ImagePartType.Png);
            using (var imgStream = new MemoryStream(diagramPng))
            {
                imagePart.FeedData(imgStream);
            }

            string relId = mainPart.GetIdOfPart(imagePart);
            body.AppendChild(new Paragraph(new Run(CreateWordImageDrawing(relId, "Lectio Architecture Diagram"))));

            mainPart.Document.Save();
        }

        return ms.ToArray();
    }

    public static byte[] CreateArchitectureDeckBytes()
    {
        byte[] diagramPng = CreateDiagramPng(240, 140, "Client -> API -> RAG");

        using var ms = new MemoryStream();
        using (PresentationDocument presentationDoc = PresentationDocument.Create(ms, PresentationDocumentType.Presentation, autoSave: true))
        {
            presentationDoc.PackageProperties.Title = "Lectio Architecture Deck";
            presentationDoc.PackageProperties.Creator = "Lectio Synthetic Fixture Generator";

            PresentationPart presentationPart = presentationDoc.AddPresentationPart();
            SlideMasterPart slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
            SlideLayoutPart slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
            ThemePart themePart = slideMasterPart.AddNewPart<ThemePart>();

            themePart.Theme = CreateMinimalTheme();

            slideLayoutPart.SlideLayout = new P.SlideLayout(
                new P.CommonSlideData(
                    new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(new A.TransformGroup()))))
            { Type = P.SlideLayoutValues.Blank };
            slideLayoutPart.AddPart(slideMasterPart);

            slideMasterPart.SlideMaster = new P.SlideMaster(
                new P.CommonSlideData(
                    new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(new A.TransformGroup()))),
                new P.ColorMap
                {
                    Background1 = A.ColorSchemeIndexValues.Light1,
                    Text1 = A.ColorSchemeIndexValues.Dark1,
                    Background2 = A.ColorSchemeIndexValues.Light2,
                    Text2 = A.ColorSchemeIndexValues.Dark2,
                    Accent1 = A.ColorSchemeIndexValues.Accent1,
                    Accent2 = A.ColorSchemeIndexValues.Accent2,
                    Accent3 = A.ColorSchemeIndexValues.Accent3,
                    Accent4 = A.ColorSchemeIndexValues.Accent4,
                    Accent5 = A.ColorSchemeIndexValues.Accent5,
                    Accent6 = A.ColorSchemeIndexValues.Accent6,
                    Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
                    FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink,
                },
                new P.SlideLayoutIdList(
                    new P.SlideLayoutId
                    {
                        Id = 2147483649U,
                        RelationshipId = slideMasterPart.GetIdOfPart(slideLayoutPart),
                    }));

            presentationPart.Presentation = new P.Presentation(
                new P.SlideMasterIdList(
                    new P.SlideMasterId
                    {
                        Id = 2147483648U,
                        RelationshipId = presentationPart.GetIdOfPart(slideMasterPart),
                    }),
                new P.SlideIdList(),
                new P.SlideSize { Cx = 9144000, Cy = 6858000, Type = P.SlideSizeValues.Screen4x3 },
                new P.NotesSize { Cx = 6858000, Cy = 9144000 });

            // Slide 1: Title + bullet shape + simple table + embedded diagram PNG + speaker notes
            SlidePart slide1Part = AddSlide(presentationPart, slideLayoutPart, 256U);
            P.ShapeTree tree1 = slide1Part.Slide!.CommonSlideData!.ShapeTree!;
            tree1.AppendChild(CreateSlideTextShape(2U, "Title1", P.PlaceholderValues.Title, "企業解析架構 Architecture", isBullet: false));
            tree1.AppendChild(CreateSlideTextShape(3U, "Body1", P.PlaceholderValues.Body, "支援雙引擎解析與智慧切片", isBullet: true));
            tree1.AppendChild(CreateSlideSimpleTableFrame(4U));

            ImagePart imgPart = slide1Part.AddImagePart(ImagePartType.Png);
            using (var imgStream = new MemoryStream(diagramPng))
            {
                imgPart.FeedData(imgStream);
            }

            string imgRelId = slide1Part.GetIdOfPart(imgPart);
            tree1.AppendChild(CreateSlidePictureShape(5U, imgRelId, "Architecture Topology Diagram"));
            AddSpeakerNotes(slide1Part, "講者備忘：說明雙引擎與 VLM 架構。");

            // Slide 2: Title + shape text + merged table + arrow shape + speaker notes
            SlidePart slide2Part = AddSlide(presentationPart, slideLayoutPart, 257U);
            P.ShapeTree tree2 = slide2Part.Slide!.CommonSlideData!.ShapeTree!;
            tree2.AppendChild(CreateSlideTextShape(2U, "Title2", P.PlaceholderValues.CenteredTitle, "部署拓樸與矩陣 Deployment", isBullet: false));
            tree2.AppendChild(CreateSlideTextShape(3U, "Body2", P.PlaceholderValues.Body, "Linux 容器配置 Noto CJK 字型", isBullet: false));
            tree2.AppendChild(CreateSlideMergedTableFrame(4U));
            tree2.AppendChild(CreateSlideFlowArrowShape(5U));
            AddSpeakerNotes(slide2Part, "講者備忘：強調 fontconfig 與 fc-cache。");

            presentationPart.Presentation.Save();
        }

        return ms.ToArray();
    }

    public static byte[] CreateBig5TextBytes()
    {
        const string content =
            "繁體中文企業知識庫黃金測試文件（Big5 無 BOM 編碼）。\n\n" +
            "本文件完全由合成脫敏文字組成，用於驗證 Lectio 純文字解析器在面對傳統 Big5（Code Page 950）檔案時，" +
            "能夠精準偵測編碼並正確解碼，不產生任何亂碼或替代字元。\n\n" +
            "後續結構感知切片器應將本文件切分為語意連貫的區塊，並保留正確的檔案來源中繼資料。";

        Encoding big5 = Encoding.GetEncoding(950);
        return big5.GetBytes(content);
    }

    public static byte[] CreateMultiPagePdfBytes()
    {
        byte[] scannedPagePng = CreateScannedPagePng();

        // Check if SKDocument.CreatePdf or PdfDocumentBuilder is better.
        // Here we test SKDocument.CreatePdf vs PdfDocumentBuilder:
        // PdfDocumentBuilder with Standard14Font for ASCII + TrueType font if available,
        // OR SKDocument.CreatePdf for bilingual CJK+English vector pages + raster scanned page!
        // Let's use SKDocument.CreatePdf when CJK font is resolvable, with clean text drawing + scanned image page.
        using var ms = new MemoryStream();
        using (SKDocument pdfDoc = SKDocument.CreatePdf(ms))
        {
            // Page 1: Bilingual Chinese + English native text page
            using (SKCanvas canvas1 = pdfDoc.BeginPage(595f, 842f))
            {
                canvas1.Clear(SKColors.White);
                DrawBilingualParagraphs(
                    canvas1,
                    "Lectio RAG Document Pipeline - Page 1 / 技術架構總覽",
                    [
                        "Lectio parses Word, Excel, PowerPoint, PDF, images, and legacy encodings into unified Markdown and HTML tables.",
                        "本頁包含充足的中英雙語向量內容，驗證純文字擷取、段落正規化與頁面密度計算。",
                        "Native digital PDF pages exceed the text density threshold so vision fallback stays disabled when unnecessary.",
                        "開源引擎採用 PdfPig 擷取內容，企業版引擎則透過 Aspose.PDF.Drawing 實現解析與渲染。",
                    ]);
                pdfDoc.EndPage();
            }

            // Page 2: Bilingual Chinese + English native text page
            using (SKCanvas canvas2 = pdfDoc.BeginPage(595f, 842f))
            {
                canvas2.Clear(SKColors.White);
                DrawBilingualParagraphs(
                    canvas2,
                    "Structure-Aware Chunking - Page 2 / 切片檢索策略",
                    [
                        "StructureAwareChunker preserves heading paths, repeats table headers on split slices, and protects merged HTML tables.",
                        "本頁繼續提供充足的中英雙語測試內容，確保跨頁文件在無須視覺辨識的情況下完成切片。",
                        "When EnableVision is false, deferred PageImageProvider callbacks are never invoked, preserving zero rendering overhead.",
                        "結構感知切片與表格保留可強化企業知識庫管線的檢索準確度與溯源完整性。",
                    ]);
                pdfDoc.EndPage();
            }

            // Page 3: Simulated scanned PDF page (raster PNG image only, zero selectable text -> triggers NeedsVisionFallback)
            using (SKCanvas canvas3 = pdfDoc.BeginPage(595f, 842f))
            {
                canvas3.Clear(SKColors.White);
                using SKImage scannedImg = SKImage.FromEncodedData(scannedPagePng);
                canvas3.DrawImage(scannedImg, new SKRect(50f, 120f, 545f, 520f), new SKSamplingOptions(SKFilterMode.Linear));
                pdfDoc.EndPage();
            }

            pdfDoc.Close();
        }

        return ms.ToArray();
    }

    private static void DrawBilingualParagraphs(SKCanvas canvas, string heading, IReadOnlyList<string> paragraphs)
    {
        using var paint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true,
        };

        using SKTypeface cjkTypeface = ResolveBilingualTypeface();

        using var headingFont = new SKFont(cjkTypeface, 16f);
        using var bodyFont = new SKFont(cjkTypeface, 11f);

        float y = 72f;
        canvas.DrawText(heading, 48f, y, SKTextAlign.Left, headingFont, paint);
        y += 32f;

        foreach (string paragraph in paragraphs)
        {
            // Wrap long lines cleanly across page width so glyphs don't clip
            foreach (string line in WrapText(paragraph, 58))
            {
                canvas.DrawText(line, 48f, y, SKTextAlign.Left, bodyFont, paint);
                y += 18f;
            }

            y += 10f;
        }
    }

    private static SKTypeface ResolveBilingualTypeface()
    {
        return SKFontManager.Default.MatchCharacter('繁')
            ?? SKFontManager.Default.MatchCharacter('中')
            ?? SKTypeface.Default;
    }

    private static A.Theme CreateMinimalTheme() =>
        new(
            new A.ThemeElements(
                new A.ColorScheme(
                    new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
                    new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
                    new A.Dark2Color(new A.RgbColorModelHex { Val = "1F497D" }),
                    new A.Light2Color(new A.RgbColorModelHex { Val = "EEECE1" }),
                    new A.Accent1Color(new A.RgbColorModelHex { Val = "4F81BD" }),
                    new A.Accent2Color(new A.RgbColorModelHex { Val = "C0504D" }),
                    new A.Accent3Color(new A.RgbColorModelHex { Val = "9BBB59" }),
                    new A.Accent4Color(new A.RgbColorModelHex { Val = "8064A2" }),
                    new A.Accent5Color(new A.RgbColorModelHex { Val = "4BACC6" }),
                    new A.Accent6Color(new A.RgbColorModelHex { Val = "F79646" }),
                    new A.Hyperlink(new A.RgbColorModelHex { Val = "0000FF" }),
                    new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "800080" }))
                { Name = "Office" },
                new A.FontScheme(
                    new A.MajorFont(
                        new A.LatinFont { Typeface = "Calibri" },
                        new A.EastAsianFont { Typeface = string.Empty },
                        new A.ComplexScriptFont { Typeface = string.Empty }),
                    new A.MinorFont(
                        new A.LatinFont { Typeface = "Calibri" },
                        new A.EastAsianFont { Typeface = string.Empty },
                        new A.ComplexScriptFont { Typeface = string.Empty }))
                { Name = "Office" },
                new A.FormatScheme(
                    new A.FillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })),
                    new A.LineStyleList(new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor }))),
                    new A.EffectStyleList(new A.EffectStyle(new A.EffectList())),
                    new A.BackgroundFillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })))
                { Name = "Office" }))
        { Name = "Office Theme" };

    private static IEnumerable<string> WrapText(string text, int maxCharsPerLine)
    {
        if (text.Length <= maxCharsPerLine)
        {
            yield return text;
            yield break;
        }

        int index = 0;
        while (index < text.Length)
        {
            int length = Math.Min(maxCharsPerLine, text.Length - index);
            if (index + length < text.Length)
            {
                int lastSpace = text.LastIndexOf(' ', index + length - 1, length);
                if (lastSpace > index + 12)
                {
                    length = lastSpace - index + 1;
                }
            }

            yield return text.Substring(index, length).TrimEnd();
            index += length;
        }
    }

    private static byte[] CreateScannedPagePng()
    {
        using var bitmap = new SKBitmap(640, 420);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(248, 249, 250));

        using var borderPaint = new SKPaint
        {
            Color = SKColors.DarkSlateGray,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3f,
            IsAntialias = true,
        };
        canvas.DrawRect(new SKRect(16, 16, 624, 404), borderPaint);

        using var textPaint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true,
        };
        using SKTypeface typeface = ResolveBilingualTypeface();
        using var titleFont = new SKFont(typeface, 24f);
        using var bodyFont = new SKFont(typeface, 16f);

        canvas.DrawText("掃描文件模擬頁 (Scanned Appendix)", 40f, 80f, SKTextAlign.Left, titleFont, textPaint);
        canvas.DrawText("Item A: Synthetic Invoice #INV-2026-001", 40f, 150f, SKTextAlign.Left, bodyFont, textPaint);
        canvas.DrawText("Amount: USD 12,500.00 (OCR Required)", 40f, 195f, SKTextAlign.Left, bodyFont, textPaint);

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] CreateDiagramPng(int width, int height, string label)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        using var fillPaint = new SKPaint
        {
            Color = SKColors.SteelBlue,
            IsAntialias = true,
        };
        canvas.DrawRoundRect(new SKRect(8, 8, width - 8, height - 8), 8, 8, fillPaint);

        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
        };
        using var font = new SKFont(SKTypeface.Default, 16f);
        canvas.DrawText(label, 20f, height / 2f + 6f, SKTextAlign.Left, font, textPaint);

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static Paragraph CreateListItemParagraph(string text) =>
        new(
            new ParagraphProperties(
                new NumberingProperties(
                    new NumberingLevelReference { Val = 0 },
                    new NumberingId { Val = 1 })),
            new Run(new Text(text)));

    private static TableCell CreateWordCell(string text, int gridSpan = 1, MergedCellValues? verticalMerge = null)
    {
        var tcPr = new TableCellProperties();
        if (gridSpan > 1)
        {
            tcPr.AppendChild(new GridSpan { Val = gridSpan });
        }

        if (verticalMerge is not null)
        {
            tcPr.AppendChild(new VerticalMerge { Val = verticalMerge.Value });
        }

        return new TableCell(
            tcPr,
            new Paragraph(new Run(new Text(text))));
    }

    private static Drawing CreateWordImageDrawing(string relationshipId, string altText) =>
        new(
            new DW.Inline(
                new DW.Extent { Cx = 990000L, Cy = 792000L },
                new DW.DocProperties { Id = 1U, Name = "Diagram1", Description = altText },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0U, Name = "diagram.png", Description = altText },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = 990000L, Cy = 792000L }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture",
                    })));

    private static SlidePart AddSlide(PresentationPart presentationPart, SlideLayoutPart layoutPart, uint slideId)
    {
        SlidePart slidePart = presentationPart.AddNewPart<SlidePart>();
        slidePart.AddPart(layoutPart);
        slidePart.Slide = new P.Slide(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(new A.TransformGroup()))));

        presentationPart.Presentation!.SlideIdList!.AppendChild(new P.SlideId
        {
            Id = slideId,
            RelationshipId = presentationPart.GetIdOfPart(slidePart),
        });

        return slidePart;
    }

    private static void AddSpeakerNotes(SlidePart slidePart, string noteText)
    {
        NotesSlidePart notesPart = slidePart.AddNewPart<NotesSlidePart>();
        notesPart.NotesSlide = new P.NotesSlide(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(new A.TransformGroup()),
                    new P.Shape(
                        new P.NonVisualShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 2U, Name = "SlideImage" },
                            new P.NonVisualShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties(
                                new P.PlaceholderShape { Type = P.PlaceholderValues.SlideImage })),
                        new P.ShapeProperties()),
                    new P.Shape(
                        new P.NonVisualShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 3U, Name = "Notes" },
                            new P.NonVisualShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties(
                                new P.PlaceholderShape { Type = P.PlaceholderValues.Body })),
                        new P.ShapeProperties(),
                        new P.TextBody(
                            new A.BodyProperties(),
                            new A.ListStyle(),
                            new A.Paragraph(new A.Run(new A.Text(noteText))))))));
    }

    private static P.Shape CreateSlideTextShape(
        uint id,
        string name,
        P.PlaceholderValues placeholderType,
        string text,
        bool isBullet)
    {
        var paragraph = new A.Paragraph();
        if (isBullet)
        {
            paragraph.ParagraphProperties = new A.ParagraphProperties(new A.CharacterBullet { Char = "•" });
        }

        paragraph.AppendChild(new A.Run(new A.Text(text)));

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties(
                    new P.PlaceholderShape { Type = placeholderType })),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = 457200L, Y = isBullet ? 1500000L : 400000L },
                    new A.Extents { Cx = 8000000L, Cy = 800000L }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }),
            new P.TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                paragraph));
    }

    private static P.Shape CreateSlideFlowArrowShape(uint id) =>
        new(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = "FlowArrow" },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = 5000000L, Y = 2600000L },
                    new A.Extents { Cx = 1200000L, Cy = 600000L }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.RightArrow }));

    private static P.Picture CreateSlidePictureShape(uint id, string relId, string altText) =>
        new(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = "DiagramPicture", Description = altText },
                new P.NonVisualPictureDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(
                new A.Blip { Embed = relId },
                new A.Stretch(new A.FillRectangle())),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = 5000000L, Y = 2200000L },
                    new A.Extents { Cx = 2400000L, Cy = 1400000L }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));

    private static P.GraphicFrame CreateSlideSimpleTableFrame(uint id)
    {
        var table = new A.Table(
            new A.TableProperties(),
            new A.TableGrid(new A.GridColumn { Width = 1800000L }, new A.GridColumn { Width = 2400000L }),
            new A.TableRow(CreateDrawingCell("Layer"), CreateDrawingCell("Module")) { Height = 370840L },
            new A.TableRow(CreateDrawingCell("Parser"), CreateDrawingCell("OpenSource / Aspose")) { Height = 370840L },
            new A.TableRow(CreateDrawingCell("Vision"), CreateDrawingCell("OpenAI-Compatible VLM")) { Height = 370840L });

        return WrapTableInGraphicFrame(id, table);
    }

    private static P.GraphicFrame CreateSlideMergedTableFrame(uint id)
    {
        var table = new A.Table(
            new A.TableProperties(),
            new A.TableGrid(
                new A.GridColumn { Width = 1400000L },
                new A.GridColumn { Width = 1400000L },
                new A.GridColumn { Width = 1400000L }),
            new A.TableRow(
                CreateDrawingCell("Phase", gridSpan: 2),
                CreateDrawingCell(string.Empty, hMerge: true),
                CreateDrawingCell("Status"))
            { Height = 370840L },
            new A.TableRow(
                CreateDrawingCell("2026", rowSpan: 2),
                CreateDrawingCell("H1"),
                CreateDrawingCell("Done"))
            { Height = 370840L },
            new A.TableRow(
                CreateDrawingCell(string.Empty, vMerge: true),
                CreateDrawingCell("H2"),
                CreateDrawingCell("Active"))
            { Height = 370840L });

        return WrapTableInGraphicFrame(id, table);
    }

    private static P.GraphicFrame WrapTableInGraphicFrame(uint id, A.Table table) =>
        new(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = "Table" },
                new P.NonVisualGraphicFrameDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(new A.Offset { X = 457200L, Y = 2200000L }, new A.Extents { Cx = 4200000L, Cy = 1200000L }),
            new A.Graphic(
                new A.GraphicData(table)
                {
                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/table",
                }));

    private static A.TableCell CreateDrawingCell(
        string text,
        int gridSpan = 1,
        int rowSpan = 1,
        bool hMerge = false,
        bool vMerge = false)
    {
        var cell = new A.TableCell(
            new A.TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                new A.Paragraph(new A.Run(new A.Text(text)))),
            new A.TableCellProperties());

        if (gridSpan > 1)
        {
            cell.GridSpan = gridSpan;
        }

        if (rowSpan > 1)
        {
            cell.RowSpan = rowSpan;
        }

        if (hMerge)
        {
            cell.HorizontalMerge = true;
        }

        if (vMerge)
        {
            cell.VerticalMerge = true;
        }

        return cell;
    }
}
