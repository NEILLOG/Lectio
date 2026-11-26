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
