# Lectio 細部執行計畫（Sub-Agent Execution Specs）

> **給主模型的使用方式**：派發任務時，請指定對應的 `SP-XX` 區塊內容，並要求 Sub-agent 嚴格遵守 [master-plan.md](./master-plan.md) 與 [AGENTS.md](../../AGENTS.md) 中的「自治執行憲法」與標準回報格式。

---

## SP-01：Solution 骨架、中央套件管理與開發環境確認

- **建議模型**：`flash`（低複雜度）
- **前置依賴**：無
- **預設決策邊界**：
  - 目標框架固定為 `net10.0`，測試框架使用 `xUnit`（`xunit` + `Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio`）。
  - 專案根目錄結構嚴格採用 `src/`、`tools/`、`tests/`、`deploy/` 四目錄（已預建基礎檔，補齊 `Lectio.slnx` 與版本設定即可）。
  - 若本機環境尚未安裝 `.NET 10` SDK，先執行 `dotnet --info` 確認並於回報標記 `BLOCKED`。

### 實作任務
1. 確認/建立 `.NET 10` Solution 檔 `Lectio.slnx`。
2. 檢視並完善根目錄 `Directory.Build.props` 與 `Directory.Packages.props`（啟用 Central Package Management，於 `Aspose.*` 區塊註記「需對齊公司授權到期日 Subscription Expiry」）。
3. 確認 `.gitignore`、`AGENTS.md`、`.editorconfig` 規則完整無遺漏。
4. 確認 `dotnet --info` 與 `dotnet build Lectio.slnx` 正常運作。

### 自驗收標準
- 執行 `dotnet --info` 與 `dotnet build Lectio.slnx` 均無錯誤。

---

## SP-02：`Lectio.Abstractions` 核心契約與統一中間模型

- **建議模型**：`pro`（核心契約，不可有設計缺陷；或 `flash` 實作後由主模型逐行審查）
- **前置依賴**：`SP-01`
- **預設決策邊界**：
  - 本專案**零第三方 NuGet 依賴**（僅使用 .NET BCL）。
  - 所有模型優先使用 `sealed record` 或不可變集合介面（`IReadOnlyList<T>`），便於序列化成 JSON 與單元測試比對。
  - 視覺圖片採「可為空 + 延遲產生（`Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>>>?`）」，確保未啟用 Vision 時零額外渲染成本。

### 實作任務
1. 建立 `src/Lectio.Abstractions/Lectio.Abstractions.csproj` 並加入 `Lectio.slnx`。
2. 設計統一解析結果模型：
   - `ParsedDocument`：`FileName`、`FileExtension`、`DocumentKind`（Word / Excel / PowerPoint / Pdf / Image / Text）、`Metadata`（字典）、`Sections`（`IReadOnlyList<DocumentSection>`）、`Warnings`（例如 Evaluation Mode、密碼保護、缺字型警告）。
   - `DocumentSection`：代表「章節 / 分頁 / 投影片 / Sheet」，含 `Title`、`HeadingPath`（`IReadOnlyList<string>`）、`PageNumber?`、`SlideNumber?`、`SheetName?`、`Blocks`（`IReadOnlyList<DocumentBlock>`）、`SpeakerNotes?`、`PageImageProvider?`（可選延遲轉圖）。
   - `DocumentBlock`（多型抽象基底）：`HeadingBlock`、`ParagraphBlock`、`TableBlock`（含 `Headers`、`Rows`、`HasMergedCells`、`HtmlRepresentation`、`MarkdownRepresentation`）、`ImageBlock`（含 `Caption?`、`AltText?`、`ImageBytesProvider`）、`CodeBlock`。
3. 設計統一切片模型：
   - `DocumentChunk`：`Index`、`Content`（最終給 Embedding 的純淨文字）、`ContextHeader`（如 `[報告.xlsx > 營收表]`）、`EstimatedTokens`、`Source`（`ChunkSourceMetadata`：檔名、頁碼、投影片號、Sheet、起訖列號、章節路徑）。
   - `ChunkOptions`：`MaxTokens`（預設 512）、`OverlapTokens`（預設 64）、`InjectTableHeaders`（預設 true）、`SlideAsSingleChunk`（預設 true）。
4. 設計核心介面與能力宣告：
   - `ParserCapabilities`（`SupportsPageRendering`、`SupportsChartRendering`、`SupportsLegacyFormats`、`SupportsFormulaCalculation`）。
   - `IDocumentParser`：`SupportedExtensions`、`Priority`、`Capabilities`、`ParseAsync(Stream content, ParseRequest request, CancellationToken ct)`。
   - `IVisionExtractor`：`ExtractAsync(ReadOnlyMemory<byte> imageBytes, VisionTaskType taskType, VisionContext? context, CancellationToken ct)`。
   - `IDocumentChunker`：`Chunk(ParsedDocument document, ChunkOptions? options = null)`。
   - `ILectioPipeline`：整合解析 + 可選視覺補全 + 切片的高階入口介面。

### 自驗收標準
- `dotnet build src/Lectio.Abstractions` 零錯誤、零警告（含 XML 文件註解檢查）。
- 檢查 `.csproj` 確認無任何第三方 `PackageReference`。

---

## SP-03：`Lectio.Parsers.Text`（純文字、程式碼、CSV 與圖片前處理）

- **建議模型**：`flash`
- **前置依賴**：`SP-02`（可與 `SP-04`、`SP-05`、`SP-06`、`SP-07` 平行）
- **預設決策邊界**：
  - 編碼偵測採用 `UtfUnknown` + 註冊 `CodePagesEncodingProvider.Instance`（確保支援 Big5 / Shift-JIS / GBK）。
  - 支援副檔名：`.txt`, `.md`, `.markdown`, `.csv`, `.json`, `.xml`, `.yaml`, `.yml`, `.log`, `.cs`, `.py`, `.ts`, `.js`, `.sql`, `.png`, `.jpg`, `.jpeg`, `.webp`, `.tiff`, `.bmp`。
  - 單檔大小預設防呆上限 50MB（可透過 Options 調整）。

### 實作任務
1. 建立 `src/Lectio.Parsers.Text/Lectio.Parsers.Text.csproj`，僅引用 `Lectio.Abstractions` 與 `UtfUnknown`。
2. 實作 `PlainTextParser`：
   - 自動偵測 BOM 與無 BOM 編碼（特別針對繁體中文 Big5 與 UTF-8 驗證）。
   - Markdown 檔自動解析 `#` 標題層級填入 `DocumentSection.HeadingPath`；程式碼檔包成 `CodeBlock` 並保留語言標記。
3. 實作 `CsvParser`：
   - 支援自動偵測分隔符（`,` / `\t`）與引號跳脫，將 CSV 轉成 `TableBlock`（保留欄位表頭供下游切片表頭注入）。
4. 實作 `ImageDocumentParser`：
   - 讀取圖片為 `ImageBlock`，若解析選項允許且系統有註冊 `IVisionExtractor`，標記需由視覺引擎提取文字與語意描述。
5. 建立 `tests/Lectio.Parsers.Text.Tests`，撰寫單元測試涵蓋：Big5 中文文字檔、UTF-8 Markdown 多層標題、含逗號引號的 CSV、圖片封裝。

### 自驗收標準
- `dotnet test tests/Lectio.Parsers.Text.Tests` 100% 通過。

---

## SP-04：`Lectio.Vision`（GPU 視覺 / OCR 轉接器與限流保護）

- **建議模型**：`flash`
- **前置依賴**：`SP-02`（可平行）
- **預設決策邊界**：
  - 實作標準 OpenAI Chat Completions 相容 API（`POST /v1/chat/completions`，帶 `image_url` base64 data URI），完整相容 `vLLM`、`SGLang`、`Ollama` 與雲端 OpenAI API。
  - 預設 `MaxConcurrency = 2`（使用 `SemaphoreSlim` 保護公司 L40S 線上 27B 對話算力），預設單頁請求逾時 60 秒、指數退避重試 2 次（僅針對 429 / 5xx / 網路瞬斷）。

### 實作任務
1. 建立 `src/Lectio.Vision/Lectio.Vision.csproj`。
2. 設計 `OpenAiVisionOptions`：`Endpoint`、`ApiKey?`、`Model`、`MaxConcurrency`、`TimeoutSeconds`、`MaxTokens`、`CustomPrompts`（可覆寫各任務 Prompt）。
3. 實作 `VisionPromptCatalog`（內建繁體中文最佳化 Prompt）：
   - `PdfPageToMarkdown`：指示嚴格依閱讀順序輸出乾淨 Markdown，複雜合併格輸出 HTML `<table>`，數學公式用 LaTeX，不憑空捏造文字。
   - `SlideDiagramDescribe`：專注描述投影片中的流程圖、架構關係與箭頭流向，補足純文字抽取不足。
   - `ChartSummary`：總結圖表軸線、關鍵數據與趨勢。
   - `GeneralImageOcr`：提取圖片中可見文字並簡述畫面內容。
4. 實作 `OpenAiCompatibleVisionExtractor : IVisionExtractor`：
   - 使用 `HttpClient` + `System.Text.Json`，實作 `SemaphoreSlim` 併發閘門與錯誤重試。
5. 建立 `tests/Lectio.Vision.Tests`：使用自訂 `MockHttpMessageHandler` 驗證請求 JSON 格式、併發上限確實被 `SemaphoreSlim` 鎖在設定值、429/503 重試邏輯與逾時處理。

### 自驗收標準
- `dotnet test tests/Lectio.Vision.Tests` 100% 通過（不依賴外部網路）。

---

## SP-05：`Lectio.Chunking`（格式感知智慧切片引擎）

- **建議模型**：`flash`（若表格切分邏輯複雜或邊界測試卡關，主模型升級至 `pro`）
- **前置依賴**：`SP-02`（可平行）
- **預設決策邊界**：
  - Token 估算器採用可替換介面 `ITokenCounter`，預設提供輕量零依賴估算實作（CJK 字元約 1.5 token/字，英文約 0.25 token/字元，可讓外部抽換 `Microsoft.ML.Tokenizers`）。
  - 每個 Chunk 的 `Content` 固定包含 `ContextHeader` 前綴（可由 `ChunkOptions` 開關）。

### 實作任務
1. 建立 `src/Lectio.Chunking/Lectio.Chunking.csproj`。
2. 實作 `StructureAwareChunker : IDocumentChunker`，依 `DocumentKind` 路由至專屬策略：
   - **Word / PDF / Markdown 策略**：
     - 優先依 `DocumentSection` 與段落邊界切分，絕不從句子或表格中間硬切。
     - 每個切片繼承所屬 `HeadingPath`（例如 `[系統設計書 > 第3章 資料庫 > 索引策略]`）。
     - 支援 `OverlapTokens`（僅在同章節純文字段落間重疊，不跨章節硬疊）。
   - **Excel / CSV 表格策略（核心亮點）**：
     - 超過 `MaxTokens` 時按列（Row）分塊，**每一塊強制注入原始表頭列**，並於 `ChunkSourceMetadata` 精準標記 `SheetName` 與 `RowStart..RowEnd`。
     - 若為 `HasMergedCells == true` 的 HTML `<table>`，切分時自動保留 `<thead>...</thead>` 包裹每個切片。
   - **PowerPoint 策略**：
     - 預設一張投影片（文字 + 表格 + 視覺圖表描述 + 講者備忘稿）合併為單一 Chunk；僅當單頁超過 `MaxTokens * 1.5` 時才細切並保留投影片標題與頁碼。
3. 建立 `tests/Lectio.Chunking.Tests`：
   - 測試 100 列 Excel 切分後**每個 Chunk 都帶有表頭列且列號連續無遺漏**。
   - 測試合併儲存格 HTML 表格切分後每個 Chunk 結構完整。
   - 測試長篇多層標題 Word 切分時章節路徑正確繼承。
   - 測試 PowerPoint 投影片 + 備忘稿 + 視覺描述融合輸出。

### 自驗收標準
- `dotnet test tests/Lectio.Chunking.Tests` 100% 通過。

---

## SP-06：`Lectio.Parsers.OpenSource`（零付費授權開源降階版）

- **建議模型**：`flash`
- **前置依賴**：`SP-02`（可與 `SP-07` 平行）
- **預設決策邊界**：
  - **授權鐵律**：僅限使用 MIT / Apache-2.0 / BSD 套件：`DocumentFormat.OpenXml`、`ClosedXML`、`NPOI`、`UglyToad.PdfPig`、`PDFtoImage`。
  - 誠實宣告 `ParserCapabilities`：PPT 標記 `SupportsPageRendering = false`、Word 標記 `SupportsLegacyFormats = false`、Excel 標記 `SupportsChartRendering = false`。

### 實作任務
1. 建立 `src/Lectio.Parsers.OpenSource/Lectio.Parsers.OpenSource.csproj`。
2. 實作 `OpenXmlWordParser`（`.docx`）：
   - 透過 `DocumentFormat.OpenXml` 解析 `Heading1~6` 樣式建立階層、抽取段落與清單。
   - 完整解析 Word 表格的 `GridSpan`（colspan）與 `VerticalMerge`（rowspan），有合併格自動產生 HTML `<table>`，無合併格產生標準 Markdown Table。
   - 抽出內嵌圖片供 `ImageBlock` 使用。
3. 實作 `OpenSourceExcelParser`（`.xlsx` 用 `ClosedXML`，`.xls` 用 `NPOI`）：
   - 讀取所有可見 Sheet（過濾全空白列/欄），展開或標記合併儲存格（支援轉 HTML 表格或補齊合併值模式），讀取儲存格快取計算結果。
4. 實作 `OpenXmlPowerPointParser`（`.pptx`）：
   - 逐頁抽取投影片標題、文字方塊、表格、講者備忘稿（`NotesSlidePart`）與內嵌圖片。
5. 實作 `OpenSourcePdfParser`（`.pdf`）：
   - 用 `PdfPig` 讀頁數與逐頁文字，計算每頁文字密度以判定是否為「掃描頁 / 複雜視覺頁」。
   - 透過 `PDFtoImage` 提供延遲渲染 `PageImageProvider`（高解析度 PNG），無縫對接 `Lectio.Vision` 送 GPU VLM 解析。
6. 建立 `tests/Lectio.Parsers.OpenSource.Tests`：以程式動態產生真實的 `.docx` / `.xlsx` / `.pptx` / `.pdf` 測試記憶體串流並驗證所有解析結果。

### 自驗收標準
- `dotnet test tests/Lectio.Parsers.OpenSource.Tests` 100% 通過。
- 審查 `.csproj` 確認零商業/AGPL 套件。

---

## SP-07：`Lectio.Parsers.Aspose`（企業滿血版 + 條件授權啟動器）

- **建議模型**：`pro`（涉及 Aspose 龐大 API 簽章查證、DOM 走訪細節與跨平台 SkiaSharp 設定）
- **前置依賴**：`SP-02`（可與 `SP-06` 平行）
- **預設決策邊界**：
  - 務必於實作前先 `dotnet restore` 並查詢本地 `~/.nuget/packages/aspose.*` 內的實際 `.xml` 文件確認 API 簽章，**禁止憑記憶亂寫過時 API**。
  - 全面使用跨平台相容之 SkiaSharp 渲染（`SkiaSharp.NativeAssets.Linux.NoDependencies` 或對應套件），**嚴禁使用 `System.Drawing.Common`**。
  - 若未提供 `.lic` 路徑或檔案不存在，自動進入 Evaluation Mode 並於 `ParsedDocument.Warnings` 寫入提示，且在 Excel 解析時自動過濾名為 `Evaluation Warning` 的浮水印工作表。

### 實作任務
1. 建立 `src/Lectio.Parsers.Aspose/Lectio.Parsers.Aspose.csproj`。
2. 實作 `AsposeLicenseOptions` 與 `AsposeLicenseBootstrapper`（Thread-safe 單次初始化）：
   - 支援傳入單一 `Aspose.Total.lic` 路徑（或 `Stream`），依序呼叫 `Aspose.Words.License`、`Aspose.Cells.License`、`Aspose.Slides.License`、`Aspose.Pdf.License` 的 `SetLicense()`。
   - 支援設定自訂字型目錄（`FontDirectories`，讓 Linux 容器載入 Noto Sans CJK / 公司字型避免轉圖出現方框亂碼）。
3. 實作 `AsposeWordParser`（`.doc`, `.docx`, `.rtf`）：
   - 以 `DocumentVisitor` 或節點走訪提取標題階層、段落、清單、合併儲存格 HTML `<table>` 與內嵌圖片。
4. 實作 `AsposeExcelParser`（`.xls`, `.xlsx`, `.xlsm`, `.ods`）：
   - 解析前呼叫 `workbook.CalculateFormula()`（具例外保護與選項開關）。
   - 精準處理合併格、隱藏工作表過濾，並將 Sheet 內 `Charts` 轉為延遲 PNG 供 `Lectio.Vision` 解讀圖表。
5. 實作 `AsposePowerPointParser`（`.ppt`, `.pptx`）：
   - 雙軌設計：抽取投影片文字 + 表格 + 講者備忘稿，**同時提供 `PageImageProvider` 將整張投影片渲染為 PNG**（供 VLM 解讀流程圖與架構圖）。
6. 實作 `AsposePdfParser`（`.pdf`）：
   - 讀取頁數與每頁文字密度，並提供高 DPI 頁面轉 PNG 的 `PageImageProvider`。
7. 建立 `tests/Lectio.Parsers.Aspose.Tests`：驗證無 `.lic` 時可於 Evaluation Mode 正常運作、自動過濾評估分頁、四種格式皆可成功解析與渲染 PNG 位元組（驗證 PNG 檔頭 `89 50 4E 47`）。

### 自驗收標準
- `dotnet test tests/Lectio.Parsers.Aspose.Tests` 100% 通過。
- 確認程式碼中無 `System.Drawing` 參考、無任何 `.lic` 硬編碼或提交。

---

## SP-08：`Lectio.Extensions.DI` 與 `Lectio.Cli`（整合入口與本機驗收工具）

- **建議模型**：`flash`
- **前置依賴**：`SP-03`、`SP-04`、`SP-05`、`SP-06`、`SP-07`
- **預設決策邊界**：
  - DI 採用 Fluent Builder 模式：`services.AddLectio().UseOpenSourceParsers().UseOpenAiVision(...).UseDefaultChunker()`，同時支援 `.UseAsposeParsers(...)` 以更高 `Priority` 覆蓋同副檔名解析器。
  - CLI 使用輕量 `System.CommandLine` 或簡潔原生參數解析，不引入過度複雜依賴。

### 實作任務
1. 建立 `src/Lectio.Extensions.DI`：
   - 實作 `LectioPipeline : ILectioPipeline`：
     1. 依副檔名與 `Priority` 自動挑選最適 `IDocumentParser`。
     2. 執行解析取得 `ParsedDocument`。
     3. 若啟用 Vision 且有 `IVisionExtractor`，針對掃描 PDF 頁、PPT 視覺頁、Excel 圖表與獨立圖片批次呼叫視覺模型並將結果融合回 `DocumentSection` / `ImageBlock`。
     4. 呼叫 `IDocumentChunker` 產出最終 `IReadOnlyList<DocumentChunk>`。
   - 實作 DI 擴充方法：`AddLectio()`、`UseTextParsers()`、`UseOpenSourceParsers()`、`UseAsposeParsers()`、`UseOpenAiVision()`。
2. 建立 `tools/Lectio.Cli`：
   - 支援指令：
     - `lectio parse <file> [--engine opensource|aspose] [--license <path>] [--vision-url <url>] [--out <dir>]`
     - 同時輸出 `parsed.md`（人類肉眼檢查排版與表格用）與 `chunks.json`（檢查切片結果、表頭注入與 Metadata 用）。

### 自驗收標準
- `dotnet build Lectio.slnx` 全部綠燈。
- 使用 `Lectio.Cli` 實際跑過至少 3 種測試檔並成功產出 `parsed.md` 與 `chunks.json`。

---

## SP-09：黃金測試集、雙軌對照驗證與跨平台 Docker 範本

- **建議模型**：`flash_lite`（產生測試檔腳本）+ `flash`（整合測試與 Dockerfile）
- **前置依賴**：`SP-08`
- **預設決策邊界**：
  - 黃金測試集全部以「自動化產檔工具 / 脫敏合成資料」建置，確保不含任何公司機密且可安全存放於外部 Repo。

### 實作任務
1. 在 `tests/fixtures/` 建立脫敏黃金測試集（附產檔測試工具，確保可重現）：
   - `complex_excel.xlsx`（多 Sheet、跨欄跨列合併儲存格、SUM 公式、50+ 列資料驗證表頭注入）
   - `structured_word.docx`（3 層標題階層、含合併儲存格表格、中英文混排）
   - `architecture_deck.pptx`（多頁投影片、含形狀文字、表格與講者備忘稿）
   - `sample_big5.txt`（繁體中文 Big5 編碼純文字）
   - `sample_multi_page.pdf`（多頁中英文 PDF）
2. 建立 `tests/Lectio.Integration.Tests`：
   - 執行完整 `ILectioPipeline` 端對端測試（涵蓋 OpenSource 模式與 Aspose Evaluation 模式，搭配 Mock `IVisionExtractor`）。
   - 驗證 `dotnet pack -c Release` 能乾淨產出所有 `src/*` 的 `.nupkg` 套件。
3. 建立 `deploy/Dockerfile.sample`：
   - 展示如何在 `.NET 10` Linux 容器內正確安裝 `fonts-noto-cjk`（防中文變方框）、`libfontconfig1` 等相依，以及如何透過環境變數與 Volume 掛載 `Aspose.Total.lic`。

### 自驗收標準
- 整個 `Lectio.slnx` 執行 `dotnet test` 100% 通過、`dotnet pack -c Release` 全部打包成功。

---

## SP-10（選配）：`Lectio.Mcp`（可插拔 RAG 查詢 MCP 協議封裝）

- **建議模型**：`flash`
- **前置依賴**：`SP-08`（**僅在使用者選擇「策略 B：由元件庫封裝查詢用 MCP 協議」時執行**）
- **預設決策邊界**：
  - 本套件**不實作** Embedding 與向量庫檢索，僅定義 `IRagQueryProvider` 介面與官方 C# SDK（`ModelContextProtocol.AspNetCore`）薄層工具，交由公司私有 API 專案實作注入。

### 實作任務
1. 建立 `src/Lectio.Mcp/Lectio.Mcp.csproj`。
2. 定義 `IRagQueryProvider`：`SearchAsync(RagSearchRequest, ct)`、`GetDocumentSectionAsync(docId, pageOrSheet, ct)`、`ListKnowledgeBasesAsync(ct)`。
3. 封裝標準 MCP Tools：`search_knowledge_base`、`get_document_detail`、`list_knowledge_bases`。
4. 提供一行掛載擴充：`app.MapLectioMcp("/mcp")`（Streamable HTTP）。
5. 撰寫 Mock `IRagQueryProvider` 的 MCP Tool 單元測試。

### 自驗收標準
- `dotnet test tests/Lectio.Mcp.Tests` 100% 通過。

---

## SP-11：`Lectio.Rag.Abstractions`（官方標準 RAG 儲存、檢索與重排契約）

- **建議模型**：`pro`（核心契約設計，不可有設計缺陷；或 `flash` 實作後由主模型逐行審查）
- **前置依賴**：`SP-02`
- **預設決策邊界**：
  - **官方抽象優先，不重造輪子**：
    - Embedding 直接採用微軟官方 `Microsoft.Extensions.AI.Abstractions` 的 `IEmbeddingGenerator<string, Embedding<float>>`。
    - 向量資料庫（寫入、刪除、向量搜尋）直接採用微軟官方 `Microsoft.Extensions.VectorData.Abstractions` 的 `VectorStore` 與 `VectorStoreCollection<TKey, TRecord>`（搭配 `[VectorStoreKey]`、`[VectorStoreData]`、`[VectorStoreVector]` 標註）。
    - **禁止**將上述兩個 NuGet 套件加入 `Lectio.Abstractions`；`Lectio.Abstractions` 必須維持零第三方相依，所有 RAG 儲存與檢索契約一律放在本獨立專案 `Lectio.Rag.Abstractions`。
  - **官方缺口由 Lectio 補齊輕量自訂介面**：
    - 實體 DB 儲存（文件主檔、章節原文、知識庫中繼資料與刪除生命週期）由 Lectio 定義 `IDocumentStore`（零 ORM 相依，供外部以 EF Core / Dapper / MongoDB 實作）。
    - ReRanker（官方 MEAI 尚無內建介面）由 Lectio 定義輕量 `IReranker`（風格與 `Microsoft.Extensions.AI` 一致）。
  - **防 API 幻覺鐵律**：撰寫程式碼前必須先在 `Directory.Packages.props` 鎖定 `Microsoft.Extensions.AI.Abstractions` 與 `Microsoft.Extensions.VectorData.Abstractions` 最新穩定版本，執行 `dotnet restore` 並檢查 `~/.nuget/packages/` 下的實際 `.xml` 文件確認屬性名稱（如 `[VectorStoreData(IsIndexed = ...)]`、`VectorStoreVectorAttribute` 參數與 `VectorStoreCollection<TKey, TRecord>` 確切方法簽章）。
  - 所有公開型別一律啟用 XML 文件註解（比照 `Lectio.Abstractions`，不抑制 `CS1591`），模型優先使用 `sealed record` 與不可變集合介面（`IReadOnlyList<T>` / `IReadOnlyDictionary<string, string>`）；惟 `LectioVectorRecord` 需配合官方 `VectorStoreCollection` 序列化/反射需求使用具 `get; set;` 的 POCO 類別。

### 實作任務
1. 在 `Directory.Packages.props` 加入 `Microsoft.Extensions.AI.Abstractions` 與 `Microsoft.Extensions.VectorData.Abstractions`（最新 GA 版本），並建立 `src/Lectio.Rag.Abstractions/Lectio.Rag.Abstractions.csproj` 加入 `Lectio.slnx`。
2. 設計標準向量儲存記錄模型 `LectioVectorRecord`（供 `VectorStoreCollection<string, LectioVectorRecord>` 使用）：
   - Key 欄位：`Id`（`string`，格式建議 `{DocumentId}:{ChunkIndex}`，標註 `[VectorStoreKey]`）。
   - 可過濾 Metadata 欄位（依實際 MEVD 屬性標註可索引/過濾）：`DocumentId`、`KnowledgeBaseId`、`FileName`、`ChunkIndex`、`PageNumber`（可為空或整數）、`SlideNumber`、`SheetName`。
   - 內容與溯源欄位：`Content`、`ContextHeader`、`HeadingPath`（可序列化字串或 `string[]`，依官方 MEVD 屬性支援型別核對）、`RowStart`、`RowEnd`、`MetadataJson`（延伸自訂欄位 JSON）。
   - 向量欄位：`Vector`（`ReadOnlyMemory<float>`，向量維度透過 `VectorStoreCollectionDefinition` 動態設定，避免把維度寫死在 Attribute 上導致不同 Embedding 模型無法共用）。
   - 提供輔助工廠方法或擴充（如 `LectioVectorRecord.FromChunk(...)` 與轉回 `ChunkSourceMetadata`），確保 `DocumentChunk` 與 `LectioVectorRecord` 雙向對映零資訊流失。
3. 設計實體 DB 儲存契約 `IDocumentStore` 與模型（零 ORM 相依）：
   - `StoredDocumentRecord`：`DocumentId`、`KnowledgeBaseId`、`FileName`、`FileExtension`、`DocumentKind`、`ContentHash?`、`ChunkCount`、`CreatedAt`、`UpdatedAt`、`Metadata`、`Warnings`。
   - `StoredSectionRecord`：`DocumentId`、`SectionIndex`、`PageOrSheetKey`（統一供頁碼/投影片號/工作表名回查）、`Title?`、`HeadingPath`、`PageNumber?`、`SlideNumber?`、`SheetName?`、`Content`（Markdown 原文）、`Metadata`。
   - `StoredKnowledgeBaseSummary`：`Id`、`Name`、`Description?`、`DocumentCount`、`UpdatedAt?`。
   - `IDocumentStore` 方法：
     - `UpsertDocumentAsync(StoredDocumentRecord document, IReadOnlyList<StoredSectionRecord> sections, CancellationToken ct = default)`
     - `GetDocumentAsync(string documentId, CancellationToken ct = default)`
     - `GetSectionAsync(string documentId, string pageOrSheetKey, CancellationToken ct = default)`
     - `DeleteDocumentAsync(string documentId, CancellationToken ct = default)`
     - `ListKnowledgeBasesAsync(CancellationToken ct = default)`
     - `GetChunkIdsByDocumentAsync(string documentId, CancellationToken ct = default)`（供刪除/重建文件時精準清除向量庫內舊 Chunk Key）
4. 設計 ReRanker 契約：
   - `RerankCandidate`：`Id`、`Text`、`InitialScore`、`Metadata?`。
   - `RerankOptions`：`TopN?`、`MinScore?`、`Model?`。
   - `RerankResult`：`Id`、`OriginalIndex`、`Score`。
   - `IReranker`：`Task<IReadOnlyList<RerankResult>> RerankAsync(string query, IReadOnlyList<RerankCandidate> candidates, RerankOptions? options = null, CancellationToken ct = default)`。
5. 設計端到端入庫與檢索編排契約：
   - `IIngestionPipeline`：`IngestAsync(Stream content, IngestionRequest request, CancellationToken ct = default)`、`DeleteDocumentAsync(string documentId, string? collectionName = null, CancellationToken ct = default)`；對應模型 `IngestionRequest`（含 `DocumentId`、`KnowledgeBaseId`、`FileName`、`CollectionName`、`OverwriteExisting`、`PipelineOptions?`、`Metadata?`）與 `IngestionResult`（`DocumentId`、`ChunkCount`、`SectionCount`、`EmbeddingTokensUsed?`、`Warnings`、`Duration`）。
   - `IRetrievalPipeline`：`RetrieveAsync(RetrievalRequest request, CancellationToken ct = default)`；對應模型 `RetrievalRequest`（`Query`、`KnowledgeBaseId?`、`CollectionName?`、`TopK`、`RecallTopK?`、`MinScore?`、`EnableRerank`、`Filters?`）與 `RetrievalResult` / `RetrievalHit`（含 `ChunkId`、`DocumentId`、`FileName`、`Content`、`ContextHeader?`、`VectorScore`、`RerankScore?`、`FinalScore`、`Source`）。

### 自驗收標準
- `dotnet build src/Lectio.Rag.Abstractions` 零錯誤、零警告（含嚴格 XML 文件檢查）。
- 檢查 `src/Lectio.Abstractions/Lectio.Abstractions.csproj` 確認仍維持**零第三方相依**。
- 檢查 `src/Lectio.Rag.Abstractions/Lectio.Rag.Abstractions.csproj` 僅依賴 `Lectio.Abstractions`、`Microsoft.Extensions.AI.Abstractions` 與 `Microsoft.Extensions.VectorData.Abstractions`，絕不引入任何特定向量庫 SDK 或 ORM。

---

## SP-12：`Lectio.Rag`（通用 RAG 管線、Embedding / Reranker HTTP 轉接器與 In-Memory 實作）

- **建議模型**：`flash`
- **前置依賴**：`SP-11`
- **預設決策邊界**：
  - 本專案**絕不依賴** `Lectio.Extensions.DI`、`Lectio.Mcp`、任何 Parser 實作或特定向量庫 SDK；僅依賴 `Lectio.Abstractions`、`Lectio.Rag.Abstractions` 與輕量 `Microsoft.Extensions.*`（`Http`、`Options`、`Logging.Abstractions`、`DependencyInjection.Abstractions`）。
  - **GPU 算力保護比照 `Lectio.Vision`**：`OpenAiCompatibleEmbeddingGenerator` 與 `HttpReranker` 皆使用 `HttpClient` + `System.Text.Json`，內建 `SemaphoreSlim` 併發限流與指數退避重試（僅針對 `429` / `5xx` / 網路瞬斷）。
  - **動態維度支援**：透過 `LectioVectorStoreOptions`（如 `CollectionName`、`VectorDimensions`、`DistanceFunction`）建立 `VectorStoreCollectionDefinition`，呼叫 `VectorStore.GetCollection<string, LectioVectorRecord>(collectionName, definition)`，讓相同 `LectioVectorRecord` 模型可自由搭配 768 / 1024 / 1536 / 3072 維 Embedding 模型。
  - **In-Memory VectorStore 策略**：先查證是否有輕量獨立的微軟官方 InMemory `VectorStore` 套件（不拉入完整 `Microsoft.SemanticKernel`）；若官方套件仍綁定 SK 重度依賴，則在本專案內直接繼承官方 `VectorStore` / `VectorStoreCollection<string, LectioVectorRecord>` 實作輕量、執行緒安全、支援餘弦相似度與基本過濾的 `InMemoryLectioVectorStore`（供單元測試、本機開發與 CLI 驗收開箱即用）。
  - **入庫一致性策略**：`LectioIngestionPipeline` 在 `OverwriteExisting == true` 時，先查詢 `IDocumentStore.GetChunkIdsByDocumentAsync` 刪除舊向量，再批次算 Embedding、寫入向量庫，最後寫入 `IDocumentStore`；若寫入實體 DB 失敗，嘗試補償刪除剛寫入的新向量並回拋異常。

### 實作任務
1. 建立 `src/Lectio.Rag/Lectio.Rag.csproj` 並加入 `Lectio.slnx`。
2. 實作 `OpenAiCompatibleEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>` 與 `OpenAiEmbeddingOptions`：
   - 呼叫標準 `POST /v1/embeddings`（完整相容 `vLLM`、`SGLang`、`Ollama`、`OpenAI`、`Azure OpenAI`）。
   - 支援 `BatchSize`（預設 32）自動分批呼叫、`Dimensions?` 可選參數、`MaxConcurrency`（預設 4）、`TimeoutSeconds`、`MaxRetries` 與 `EmbeddingGeneratorMetadata`。
3. 實作 `HttpReranker : IReranker` 與 `HttpRerankerOptions`：
   - 支援主流 `/v1/rerank`（或自訂 `EndpointPath`）JSON 協定（相容 Cohere、vLLM、Jina、BGE-Reranker、TEI 常見 `{ model, query, documents, top_n }` 請求與 `{ results: [{ index, relevance_score }] }` 回應格式）。
   - 支援 `MaxConcurrency`（預設 2）、逾時、重試，以及 `FallbackToOriginalOrderOnFailure`（預設 `false`；開啟時在 Rerank 服務異常時記錄警告並降級回傳原始向量排序）。
4. 實作 `LectioIngestionPipeline : IIngestionPipeline`：
   - 串接 `ILectioPipeline`（解析 + 視覺 + 切片）→ 產出 `StoredSectionRecord`（將每個 `DocumentSection` 渲染為乾淨 Markdown）→ 批次呼叫 `IEmbeddingGenerator<string, Embedding<float>>` → 呼叫 `VectorStoreCollection<string, LectioVectorRecord>.EnsureCollectionExistsAsync()` 與 `UpsertAsync()` → 呼叫 `IDocumentStore.UpsertDocumentAsync()`。
   - 實作 `DeleteDocumentAsync`：同步清除向量庫中的舊 Chunk 與實體 DB 紀錄。
5. 實作 `LectioRetrievalPipeline : IRetrievalPipeline`：
   - 將 `RetrievalRequest.Query` 透過 `IEmbeddingGenerator` 轉為查詢向量。
   - 當啟用 Rerank 且系統有註冊 `IReranker` 時，向量檢索召回筆數自動放大為 `RecallTopK ?? Math.Max(TopK * 3, 20)`，再送交 `IReranker` 重排並依 `TopK` 與 `MinScore` 截斷。
   - 若未註冊 `IReranker` 或 `EnableRerank == false`，直接依向量相似度分數過濾並回傳（零強迫依賴）。
   - 支援依 `KnowledgeBaseId`（以及可擴充過濾條件）篩選搜尋結果。
6. 實作預設記憶體儲存供開發與測試使用：
   - `InMemoryDocumentStore : IDocumentStore`（使用 `ConcurrentDictionary`，Thread-safe）。
   - `InMemoryLectioVectorStore`（繼承官方 `VectorStore` / `VectorStoreCollection<TKey, TRecord>`，支援餘弦相似度計算與 `KnowledgeBaseId` 過濾）。
7. 建立 `tests/Lectio.Rag.Tests`：
   - 使用 `MockHttpMessageHandler` 驗證 `OpenAiCompatibleEmbeddingGenerator` 的批次切割、JSON 結構、併發上限與 429/503 重試。
   - 驗證 `HttpReranker` 的請求/回應解析、分數排序、重試與 `FallbackToOriginalOrderOnFailure` 降級行為。
   - 驗證 `LectioIngestionPipeline` 的完整寫入、覆寫舊文件刪舊向量、以及 DB 寫入失敗時的向量補償回滾。
   - 驗證 `LectioRetrievalPipeline` 在「有無 `IReranker`」「多知識庫隔離過濾」「`MinScore` 與 `TopK` 截斷」下的正確性。

### 自驗收標準
- `dotnet test tests/Lectio.Rag.Tests` 100% 通過（不依賴外部網路或實體資料庫）。
- `dotnet build src/Lectio.Rag` 零錯誤、零警告。

---

## SP-13：`Lectio.Rag` Fluent DI 整合、`Lectio.Mcp` 橋接與全鏈路 E2E 驗證

- **建議模型**：`flash`
- **前置依賴**：`SP-08`、`SP-10`、`SP-12`
- **預設決策邊界**：
  - **保持套件低耦合**：
    - `Lectio.Rag` 提供獨立 Fluent Builder 入口 `services.AddLectioRag()`（回傳 `ILectioRagBuilder`），支援鏈式呼叫：
      - `.UseOpenAiCompatibleEmbedding(opts => ...)`
      - `.UseHttpReranker(opts => ...)`
      - `.UseInMemoryStores()`（或由外部專案自行註冊官方 `VectorStore` 如 Qdrant / PgVector 與自實作的 `IDocumentStore`）
      - `.ConfigureVectorStore(opts => ...)`
    - 不將 `Lectio.Rag` 綁死進 `Lectio.Extensions.DI`（避免只需要純檔案解析的使用者被迫拉入 AI / VectorData 套件）。
  - **`Lectio.Mcp` 橋接向後相容**：
    - `Lectio.Mcp` 新增參考 `Lectio.Rag.Abstractions`（僅 Abstractions，零實作依賴），實作內建 `LectioRagQueryProvider : IRagQueryProvider`，將 `IRetrievalPipeline` 與 `IDocumentStore` 轉換為既有的 `RagSearchResult`、`DocumentSectionDetail` 與 `KnowledgeBaseInfo`。
    - 保留原本 `services.AddLectioMcp<TProvider>()` 不做任何破壞性變更，額外提供 `services.AddLectioMcpWithRag()`（或 `AddLectioMcpFromRag()`）一行接通 `Lectio.Rag`。
  - **CLI 驗收擴充**：於 `tools/Lectio.Cli` 增加選配端對端檢索試跑指令（如 `lectio rag-demo <file> --query "<q>"` 或 `ingest` / `search`），在無外部向量庫時可直接搭配 InMemory Store 驗證「解析 → 切片 → 入庫 → 搜尋」流程（不強制外部 API，未提供 Embedding URL 時給予清楚參數提示）。

### 實作任務
1. 在 `src/Lectio.Rag` 實作 `ILectioRagBuilder` 與 `LectioRagServiceCollectionExtensions`：
   - `AddLectioRag()`：註冊 `IIngestionPipeline`、`IRetrievalPipeline` 與 `LectioVectorStoreOptions`。
   - `UseOpenAiCompatibleEmbedding(...)`、`UseHttpReranker(...)`、`UseInMemoryStores()`、`UseDocumentStore<TStore>()`、`UseReranker<TReranker>()`。
   - 若外部專案已自行透過 `services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(...)` 或 `services.AddSingleton<VectorStore>(...)` 註冊官方實作（例如 Qdrant / PgVector / Ollama），管線必須無縫使用外部註冊之服務（使用 `TryAddSingleton` / 明確覆蓋語義）。
2. 在 `src/Lectio.Mcp` 實作 `LectioRagQueryProvider : IRagQueryProvider` 與 `AddLectioMcpWithRag()`：
   - `SearchAsync` → 委派給 `IRetrievalPipeline.RetrieveAsync`，將 `RetrievalHit` 對應為 `RagSearchHit`。
   - `GetDocumentSectionAsync` → 委派給 `IDocumentStore.GetSectionAsync`，對應為 `DocumentSectionDetail`。
   - `ListKnowledgeBasesAsync` → 委派給 `IDocumentStore.ListKnowledgeBasesAsync`，對應為 `KnowledgeBaseInfo`。
3. 擴充 `tests/Lectio.Mcp.Tests`：驗證 `LectioRagQueryProvider` 與 `AddLectioMcpWithRag()` 透過 `MapLectioMcp("/mcp")` 可正確回應三支 MCP Tools。
4. 擴充 `tests/Lectio.Integration.Tests`：
   - 建立全鏈路 RAG 端對端測試：同時整合 `AddLectio().UseOpenSourceParsers().UseDefaultChunker()` + `AddLectioRag().UseInMemoryStores()` + `AddLectioMcpWithRag()`（搭配確定性 Mock `IEmbeddingGenerator` 與 Mock `IReranker`）。
   - 使用 `tests/fixtures/` 的黃金樣本檔（Word / Excel / PPT / Big5 / PDF）跑通：檔案入庫 → 實體 DB 章節回查 → 向量檢索 → ReRank 排序驗證 → MCP 工具端點查詢 → 刪除文件驗證向量與 DB 雙清。
5. 驗證所有 `src/*` 專案執行 `dotnet pack -c Release` 均能乾淨產出 `.nupkg`（包含新增的 `Lectio.Rag.Abstractions` 與 `Lectio.Rag`）。

### 自驗收標準
- 整個 `Lectio.slnx` 執行 `dotnet build`（零警告）與 `dotnet test` 100% 通過。
- `dotnet pack -c Release` 全部 `src/*` 套件打包成功。
- 確認專案依賴圖無任何循環依賴，且 `Lectio.Abstractions` 與 `Lectio.Extensions.DI` 未受額外套件污染。

---

# Phase 5：儲存轉接、進度、錯誤碼與知識庫生命週期（v0.2.0）

> **共同前提**
> - 公開契約已由中控凍結於 `src/Lectio.Abstractions`（`LectioStage`、`PipelineProgress`、`LectioException`、`LectioErrorCodes`、`ILectioPipeline.ProcessAsync` 進度多載）與 `src/Lectio.Rag.Abstractions`（`IngestionProgress`、`IIngestionPipeline` 進度多載與 `DeleteKnowledgeBaseAsync`、`IDocumentStore.ListDocumentsAsync`／`DeleteKnowledgeBaseAsync`、`EmbeddingProperties`、`AnyOfFilters`）。施工時**不得修改契約**；認為契約有誤時寫進回報。
> - 介面新增成員皆為有預設實作的介面成員，第三方實作不會編譯失敗。
> - 通用元件庫紅線：不得出現發布、使用者、權限、分享、租戶、物件儲存、工作佇列等呼叫端概念，不含中文 UI 訊息。
> - 錯誤訊息用英文技術描述，**不含文件內容**，也不串接第三方例外的 `Message`（可能含內容）；原例外放 `InnerException`。
> - `OperationCanceledException`（呼叫端取消）與參數錯誤（`ArgumentException` 系列）、`NotSupportedException`（程式用法錯誤）不包裝成 `LectioException`。

## SP-14：`Lectio.Rag.Milvus`

- **建議模型**：`pro`
- **擁有檔案**：`src/Lectio.Rag.Milvus/**`、`tests/Lectio.Rag.Milvus.Tests/**`
- **預設決策邊界**：
  - 僅用 `Milvus.Client` 3.0.1；同時支援 Milvus 2.4 與 2.6，因此不用 nullable 欄位、不建 full-text／稀疏索引、不用 2.5 以後才有的語法。
  - 只支援 `VectorStoreCollection<string, LectioVectorRecord>`；其他 key／record 型別與動態集合拋 `NotSupportedException`。
  - `int?` 的 null 以哨兵值 `int.MinValue` 保存；`string?` 的 null 必須能與空字串區分並還原（做法自訂並記錄）；`string[]` 存 JSON 字串。
  - 距離與索引：集合 definition 有指定時優先，否則採 `MilvusVectorStoreOptions`（預設 COSINE、HNSW）。回傳分數維持 MEVD 語意（Cosine similarity 越大越相近）；無法正確對應的距離函式拋 `NotSupportedException`。
  - 一致性預設 `Strong`，確保寫入後可立即查到、刪除後立即查不到；可由 Options 調整搜尋的一致性。
  - 過濾值必須正確跳脫（引號、反斜線、控制字元），不可注入運算式。
  - 伺服器錯誤以 `LectioException` 拋出：無法連線、逾時、服務暫時不可用為 `vector_store_unavailable`（`IsTransient = true`）；其餘（維度不符、欄位過長、集合名稱不合法以外的伺服器拒絕）為 `vector_store_failed`。`Stage`：搜尋 `Searching`、刪除 `Deleting`、其餘 `Indexing`。
  - 連線於第一次使用時才建立；不寫死位址；帳密與 Token 不得出現在例外訊息或記錄。

### 實作任務
1. `MilvusVectorStoreOptions`：`Host`、`Port`、`UseSsl`、`Database`、`Username`、`Password`、`Token`、距離、索引種類與 HNSW 參數、VarChar 長度上限、批次大小、一致性；建構時驗證。
2. `LectioMilvusVectorStore : VectorStore` 與集合實作：存在檢查、建立（schema＋索引＋load）、刪除集合、`GetAsync`（key／多 key／filter＋skip/top）、`UpsertAsync`（單筆／批次，自動分批）、`DeleteAsync`（單筆／多筆，自動分批）、`SearchAsync`（含 `Filter`、`Skip`、`ScoreThreshold`、`IncludeVectors`）、`GetService`。既有集合維度不符時明確失敗。不支援的選項（例如 `OrderBy`）拋 `NotSupportedException`。
3. 過濾轉譯：字串／整數／`int?` 欄位 `==`、`AND`、`OR`，以及多值 any-of（`Enumerable.Contains`、`List<T>.Contains`、C# 14 產生的 `MemoryExtensions.Contains` span 形式）；值可為常數或閉包變數。`int?` 與 null 比較轉為哨兵值。其他運算式一律 `NotSupportedException`。
4. `ILectioRagBuilder.UseMilvusVectorStore(Action<MilvusVectorStoreOptions>)`，singleton，命名空間與既有 DI 擴充一致。
5. 測試：過濾轉譯、跳脫、記錄映射往返、Options 驗證、DI。整合測試以 `LECTIO_TEST_MILVUS_2_4`／`LECTIO_TEST_MILVUS_2_6`（格式 `http(s)://host:port` 或 `host:port`，帳密以 `LECTIO_TEST_MILVUS_TOKEN` 選填）開關，未設定時顯示為 Skipped；每版跑 upsert → 帶 KnowledgeBaseId 過濾搜尋 → any-of → 刪除，使用隨機集合名並於結束時清掉。

## SP-15：`Lectio.Rag.EntityFrameworkCore`

- **建議模型**：`flash`
- **擁有檔案**：`src/Lectio.Rag.EntityFrameworkCore/**`、`tests/Lectio.Rag.EntityFrameworkCore.Tests/**`、`src/Lectio.Rag/Storage/InMemoryDocumentStore.cs`、`tests/Lectio.Rag.Tests/InMemoryStoresTests.cs`
- **預設決策邊界**：
  - 只引用 `Microsoft.EntityFrameworkCore.Relational`；provider 只出現在測試。
  - `UseEfDocumentStore<TContext>()` 每次操作以 `IServiceScopeFactory` 開新 scope 取得 `TContext`，不污染呼叫端的 ChangeTracker，也不會連帶儲存呼叫端未提交的變更；因此 store 可註冊為 singleton。不參與呼叫端交易，此點寫進 XML 文件。
  - 寫入以單一交易完成，並經 `Database.CreateExecutionStrategy()`，相容啟用重試的 provider；重試時不得殘留前次追蹤狀態。
  - JSON 欄位以字串保存；時間以 UTC `DateTime` 保存，SQLite 與 PostgreSQL 的排序與 `Max` 皆須可在伺服器端執行。
  - 套件不附 migration、不呼叫 `EnsureCreated`（測試可以）。
  - `DeleteKnowledgeBaseAsync` 用集合式刪除，不載入內容；`ListDocumentsAsync` 依 `DocumentId` 排序。

### 實作任務
1. 實體、`ModelBuilder.ApplyLectioDocumentStore(string? schema = null, string tablePrefix = "lectio_")`、`EfDocumentStore<TContext>`、DI 擴充。
2. `InMemoryDocumentStore` 補上兩個新方法。
3. 契約測試：同一組抽象測試類別套用 InMemory 與 SQLite 兩種實作，涵蓋 `IDocumentStore` 全部方法（含章節鍵的大小寫／數字比對、覆寫、分頁、知識庫隔離、參數驗證）。另測 schema／前綴生效，以及不影響呼叫端 ChangeTracker。

## SP-16：入庫進度回報 ／ SP-17：有型別的錯誤 ／ SP-18：刪除整個知識庫 ／ SP-19：檢索與 Embedding 擴充

這四項共用管線檔案，因此依檔案切成兩個施工包。

### 施工包 A（解析側：SP-16 解析階段＋SP-17 解析錯誤）

- **建議模型**：`flash`
- **擁有檔案**：`src/Lectio.Parsers.*/**`、`src/Lectio.Extensions.DI/**`、`src/Lectio.Vision/**`、`tools/**`，及其對應測試專案
- **規則**：
  1. `LectioPipeline` 實作進度多載：`Parsing`、`Chunking` 兩階段，百分比 0～100 遞增；視覺辨識以 `Processed`／`Total` 回報完成數。progress 拋例外時記錄後忽略；並行的視覺工作回報時仍須保持遞增。
  2. 錯誤對應：無對應解析器→`unsupported_format`；超過大小→`file_too_large`；需要密碼或密碼錯誤→`password_protected`；檔案毀損或內容與格式不符→`corrupted_file`；`LectioPipeline` 對其餘未分類的解析／切片例外→`parse_failed`。`Stage` 一律填入。
  3. 以開源解析器開啟加密的 `.docx`／`.xlsx`／`.pptx` 時，內容是 OLE 複合檔，必須辨識為 `password_protected`，不可誤報 `corrupted_file`。
  4. 只有保護（未加密）但仍可讀取的活頁簿／工作表**維持可正常解析**，不可變成錯誤；僅在無法讀取時才回 `password_protected`。
  5. 視覺辨識失敗維持既有降級為警告的行為；唯有「視覺呼叫全部失敗，且文件沒有任何其他可用文字內容」時，`LectioPipeline` 才拋 `vision_unavailable`，`IsTransient` 依最後一個原因判定（逾時、網路、429、5xx 為 true）。`OpenAiCompatibleVisionExtractor` 本身的例外型別不變。
  6. `tools/` 若攔截舊例外型別，同步調整，使用者可見行為不退化。
- **測試**：每個錯誤碼至少一個；加密 PDF／Excel 等樣本由測試程式即時產生，不提交二進位檔；Aspose 與 OpenSource 兩軌都要驗密碼與毀損。

### 施工包 B（RAG 側：SP-16 入庫＋SP-17 RAG 錯誤＋SP-18＋SP-19）

- **建議模型**：`pro`
- **擁有檔案**：`src/Lectio.Rag/**`（`Storage/InMemoryDocumentStore.cs` 除外）、`tests/Lectio.Rag.Tests/**`（`InMemoryStoresTests.cs` 除外）
- **規則**：
  1. **進度**：`Reading` 0～5、`Parsing` 5～30、`Chunking` 30～35、`Embedding` 35～85、`Indexing` 85～99、`Completed` 100。即使 `ILectioPipeline` 沒有實作進度多載，階段順序仍須完整。progress 拋例外時記錄後忽略；失敗或取消後不再回報。
  2. **Embedding 分批**：未提供 progress 時維持單次呼叫（行為與現在完全相同）。提供 progress 時分批並以有限並行執行，以 `LectioIngestionOptions`（`ProgressBatchSize` 預設 32、`ProgressConcurrency` 預設 4）設定；結果順序與用量加總須正確，每批回報一次。
  3. **錯誤**：`LectioException` 原樣往外拋。Embedding：逾時、網路、429、5xx→`embedding_unavailable`（transient），其餘含數量不符→`embedding_failed`。向量庫：逾時或網路→`vector_store_unavailable`（transient），其餘→`vector_store_failed`。文件庫→`document_store_failed`，`IsTransient` 參考例外鏈中的 `DbException.IsTransient`、逾時與網路例外。檢索的查詢向量化 `Stage` 為 `Embedding`，搜尋為 `Searching`。`OpenAiCompatibleEmbeddingGenerator`、`HttpReranker` 自身例外型別不變，由管線包裝。
  4. **Reranker**：完全維持既有行為；`HttpReranker` 未開啟 fallback 時的例外也不改。
  5. **空內容**：`IngestAsync` 切片結果為 0 時拋 `empty_content`（`Stage = Chunking`），且必須在刪除舊向量**之前**，避免以空檔覆寫毀掉既有內容。
  6. **刪除知識庫**：每輪從頭取一頁文件，先刪該文件向量、成功後才刪文件紀錄；文件清空後，再以 `KnowledgeBaseId` 過濾清掃集合中的孤兒向量（前次入庫中斷留下的），最後呼叫文件庫 `DeleteKnowledgeBaseAsync` 收尾。清掃須有無進展保護，不可無限迴圈；向量庫不支援過濾式 `GetAsync`（`NotSupportedException`）時記錄警告並略過清掃。失敗時拋 `LectioException`（`Stage = Deleting`），重呼叫可完成。
  7. **多值過濾**：內建欄位轉成 `Enumerable.Contains` 運算式下推，自訂 metadata 沿用既有的事後比對。空清單或整數欄位全部無法解析時，直接回傳空結果，**不可**把 `Expression.Constant(false)` 送進向量庫（既有 `Filters` 的同樣情況一併修正）。
  8. **Embedding 附加屬性**：經 `EmbeddingGenerationOptions.AdditionalProperties` 傳遞；`OpenAiCompatibleEmbeddingGenerator` 併入請求本文最上層，支援巢狀物件與陣列；與保留欄位（`model`、`input`、`dimensions`、`encoding_format`）衝突時拋 `ArgumentException`。未提供時 options 傳 null，請求本文逐位元組相同。
- **測試**：階段順序、遞增、各階段失敗即停、取消、progress 拋例外；各錯誤碼；重入刪除（先失敗一次再成功）與跨庫隔離；多值過濾；請求本文前後一致。

## 收斂包（SP-14～19）

- **建議模型**：`flash`；**前置**：上述施工包全數合併並通過 Gate
- 補齊：Milvus 上的 `DeleteKnowledgeBaseAsync` 整合測試（環境變數開關）；EF（SQLite）＋InMemory 向量庫的全鏈路測試（進度、刪庫、錯誤碼）；README 使用範例與 0.2.0 遷移說明。
- `dotnet build` 0 警告、`dotnet test` 全綠、`dotnet pack -c Release` 產出全部 `0.2.0` 套件。


---

# Phase 6：章節存取（v0.2.1）

來源：整合方回報 0.2.0 整合結果，提出一個通用能力缺口與一項文件補充。只新增成員與一個可為 null 的欄位，不破壞相容。

## SP-20：章節存取與命中對應

- **目的**：從檢索命中可靠地取回所屬章節。0.2.0 的 `HeadingPath` 可能重複或為空，無頁碼文件的 `PageOrSheetKey` 又是未暴露的章節序號。
- **擁有檔案**：`src/Lectio.Abstractions/Chunking/ChunkSourceMetadata.cs`、`src/Lectio.Chunking/StructureAwareChunker.cs`、`src/Lectio.Rag.Abstractions/{Vectors,Storage}/**`、`src/Lectio.Rag/Storage/**`、`src/Lectio.Rag.EntityFrameworkCore/EfDocumentStore.cs`、`src/Lectio.Rag.Milvus/**` 與對應測試。
- **介面**：`ChunkSourceMetadata.SectionIndex`（int?，由切片器填入）；`LectioVectorRecord.SectionIndex`（int?，入庫時寫入、檢索時還原到 `Source`）；`IDocumentStore.ListSectionsAsync`、`GetSectionByIndexAsync`（預設拋 `NotSupportedException`）；`StoredSectionSummary`。
- **預設決策邊界**：
  - 放在 `ChunkSourceMetadata` 而非 `RetrievalHit`：切片器是唯一知道章節序號的地方，放這裡 `DocumentChunk`、`RetrievalHit.Source` 與 MCP 輸出都能取得。
  - Milvus：`SectionIndex` 是選用欄位。新集合會建立；舊集合缺此欄位時不視為不相容，寫入時略過、讀取時為 null。集合是否有此欄位以 describe 查一次後快取在連線上。
  - EF 列出章節用投影，內容只在資料庫內計算長度。
- **驗收**：InMemory 與 SQLite 共用契約測試；重複標題的 Markdown 黃金測試；0.2.0 形狀的假 gateway 可讀寫且 `SectionIndex` 為 null；Milvus 實機測試涵蓋新欄位（環境變數開關）。

## SP-21：文件補充

- README 與 `docs/releases/0.2.0-handoff.md` 第 5、6 節：整合方回報的實機驗證結果、未驗證項目、HTTP proxy 與 `NO_PROXY` 注意事項、測試環境變數接受 `https://host:port`。

---

# Phase 7：PDF 圖文混合頁的 Vision 候選（v0.2.2）

來源：整合方 Agent Workflow M4.5 附件問答需求。文字足夠但含圖表的 PDF 頁面不會送 Vision。只新增成員，預設行為不變。

## SP-22：PDF 圖文混合頁的 Vision 候選偵測

- **目的**：在既有低文字（掃描頁）判斷之外，標記含點陣圖片或向量圖形的頁面，交給既有延遲 `PageImageProvider` 與 Vision 流程。
- **擁有檔案**：`src/Lectio.Parsers.Aspose/{AsposePdfParser,AsposeParserOptions,AsposePdfGraphicsOptions}.cs`、`src/Lectio.Parsers.Aspose/Internal/PdfGraphicsInspector.cs` 與對應測試。不改 `Lectio.Abstractions`、開源解析器與 Agent Workflow。
- **介面**：`AsposeParserOptions.PdfGraphics`（`AsposePdfGraphicsOptions`）、`AsposePdfGraphicsDetection`、文件 metadata `pdfGraphicsDetection`／`pdfVisionCandidates`。
- **預設決策邊界**：
  - 預設關閉；不新增 LLM 分類呼叫，不無條件整份轉圖。
  - 以 `ImagePlacementAbsorber`（面積比例）與 `GraphicsAbsorber`（路徑幾何）判斷；忽略細線與只描邊的水平垂直外框；不得宣稱「有向量就是圖表」。
  - 偵測失敗只留警告、不標記；取消必須拋出。
- **驗收**：純文字、掃描、文字＋點陣、文字＋向量圖表、線條／框線表格五類樣本；頁碼、設定、Vision 候選標記；經 `LectioPipeline` 只對候選頁呼叫 Vision；已知誤判／漏判以測試記錄。
