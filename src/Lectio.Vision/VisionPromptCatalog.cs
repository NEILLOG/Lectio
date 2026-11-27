using System.Text;

using Lectio.Abstractions;

namespace Lectio.Vision;

/// <summary>
/// Built-in Traditional Chinese prompt catalog and prompt builder for vision-language extraction tasks.
/// </summary>
public static class VisionPromptCatalog
{
    private const string PdfPageToMarkdownPrompt =
        """
        你是一位精準的文件版面與 OCR 專家。請將這張 PDF 頁面影像內容嚴格依照自然閱讀順序（由上而下、由左至右；若為多欄版面請依欄位閱讀順序）轉錄為乾淨、結構化的 Markdown。
        規則如下：
        1. 標題請使用 Markdown 標題層級（#、##、###），條列與編號清單請維持對應格式。
        2. 一般簡單表格請輸出標準 Markdown 表格；若遇跨欄（colspan）、跨列（rowspan）或巢狀等複雜合併儲存格，請改輸出標準 HTML `<table>`（含 `<tr>`、`<th>`、`<td>` 與 `colspan`/`rowspan` 屬性）以完整保留結構。
        3. 數學公式與符號請使用 LaTeX 語法（行內公式 `$...$`、獨立公式區塊 `$$...$$`）。
        4. 若頁面包含插圖或無文字圖表，請簡要以 `[圖表說明: ...]` 標註重點。
        5. 嚴格忠於影像內容，絕對不可憑空捏造、補齊或猜測影像中不存在的文字或數字。
        6. 直接輸出轉錄結果，不要加上額外的開場白或結語。
        """;

    private const string SlideDiagramDescribePrompt =
        """
        你是一位技術簡報與視覺架構分析專家。請專注描述這張投影片影像中的視覺資訊，補足純文字抽取的語意缺口。
        規則如下：
        1. 若包含流程圖、系統架構圖、組織圖、時序圖或關係圖，請清楚說明各元件／節點的角色、分層結構、連接關係與箭頭流向。
        2. 準確列出圖表中出現的關鍵文字標籤、狀態名稱與重要數值。
        3. 若投影片僅含表格或圖表，請以結構化條列或 Markdown 表格摘要其核心邏輯。
        4. 忽略純裝飾性背景、頁碼裝飾或無實質語意的圖示，並嚴禁憑空猜測未顯示的內容。
        """;

    private const string ChartSummaryPrompt =
        """
        你是一位專業的商業與數據圖表分析師。請精確解析並總結這張圖表影像的內容：
        1. 說明圖表類型（如長條圖、折線圖、圓餅圖、散佈圖等）與圖表標題（若有）。
        2. 列出橫軸（X 軸）與縱軸（Y 軸）名稱、單位、刻度範圍及圖例（Legend）分類。
        3. 整理關鍵數據點（如最大值、最小值、轉折點、佔比最高與最低項），若圖表上直接標註數值請如實引用。
        4. 總結整體趨勢、異常變化或各序列之間的比較結論。
        5. 嚴禁自行推估未明確標示的精確數字或捏造數據。
        """;

    private const string GeneralImageOcrPrompt =
        """
        你是一位高精度的影像文字識別（OCR）與視覺理解專家。請處理這張圖片：
        1. 完整並準確地提取圖片中所有可見文字（含標題、標籤、表單欄位、印章、註記等），維持合理的閱讀順序。
        2. 若圖片同時包含重要視覺場景、圖示或畫面配置，請在文字提取後以 1 至 3 句簡述畫面內容。
        3. 嚴格忠於圖片所見，不可憑空捏造不存在的文字或細節。
        """;

    /// <summary>
    /// Returns the built-in default Traditional Chinese prompt for the specified <paramref name="taskType"/>.
    /// </summary>
    /// <param name="taskType">The semantic vision extraction task.</param>
    /// <returns>The default prompt text.</returns>
    public static string GetDefaultPrompt(VisionTaskType taskType) =>
        taskType switch
        {
            VisionTaskType.PdfPageToMarkdown => PdfPageToMarkdownPrompt,
            VisionTaskType.SlideDiagramDescribe => SlideDiagramDescribePrompt,
            VisionTaskType.ChartSummary => ChartSummaryPrompt,
            VisionTaskType.GeneralImageOcr => GeneralImageOcrPrompt,
            _ => throw new ArgumentOutOfRangeException(nameof(taskType), taskType, "Unsupported VisionTaskType."),
        };

    /// <summary>
    /// Builds the final prompt by resolving prompt overrides (<see cref="VisionContext.CustomPrompt"/> first, then
    /// <paramref name="customPrompts"/>, then the built-in catalog default) and appending any non-empty contextual metadata.
    /// </summary>
    /// <param name="taskType">The semantic vision extraction task.</param>
    /// <param name="context">Optional provenance and surrounding text context.</param>
    /// <param name="customPrompts">Optional per-task prompt overrides configured on options.</param>
    /// <returns>The composed prompt string sent to the vision model.</returns>
    public static string BuildPrompt(
        VisionTaskType taskType,
        VisionContext? context = null,
        IDictionary<VisionTaskType, string>? customPrompts = null)
    {
        string basePrompt = ResolveBasePrompt(taskType, context, customPrompts);
        if (context is null)
        {
            return basePrompt;
        }

        List<string> contextLines = BuildContextLines(context);
        if (contextLines.Count == 0)
        {
            return basePrompt;
        }

        StringBuilder builder = new(basePrompt.Length + 128);
        builder.Append(basePrompt);
        builder.Append("\n\n補充上下文（僅供語意對齊參考，請勿將上下文直接當成圖片內文字重複捏造）：");
        foreach (string line in contextLines)
        {
            builder.Append("\n- ");
            builder.Append(line);
        }

        return builder.ToString();
    }

    private static string ResolveBasePrompt(
        VisionTaskType taskType,
        VisionContext? context,
        IDictionary<VisionTaskType, string>? customPrompts)
    {
        if (!string.IsNullOrWhiteSpace(context?.CustomPrompt))
        {
            return context.CustomPrompt.Trim();
        }

        if (customPrompts is not null &&
            customPrompts.TryGetValue(taskType, out string? customPrompt) &&
            !string.IsNullOrWhiteSpace(customPrompt))
        {
            return customPrompt.Trim();
        }

        return GetDefaultPrompt(taskType);
    }

    private static List<string> BuildContextLines(VisionContext context)
    {
        List<string> lines = [];

        if (!string.IsNullOrWhiteSpace(context.FileName))
        {
            lines.Add($"檔案名稱：{context.FileName.Trim()}");
        }

        if (context.PageNumber is > 0)
        {
            lines.Add($"頁碼：第 {context.PageNumber.Value} 頁");
        }

        if (context.SlideNumber is > 0)
        {
            lines.Add($"投影片編號：第 {context.SlideNumber.Value} 張");
        }

        if (!string.IsNullOrWhiteSpace(context.SheetName))
        {
            lines.Add($"工作表名稱：{context.SheetName.Trim()}");
        }

        if (context.HeadingPath is { Count: > 0 })
        {
            string joinedPath = string.Join(" > ", context.HeadingPath.Where(static segment => !string.IsNullOrWhiteSpace(segment)));
            if (!string.IsNullOrWhiteSpace(joinedPath))
            {
                lines.Add($"所屬章節路徑：{joinedPath}");
            }
        }

        if (!string.IsNullOrWhiteSpace(context.SurroundingText))
        {
            lines.Add($"周圍文字／備註：{context.SurroundingText.Trim()}");
        }

        return lines;
    }
}
