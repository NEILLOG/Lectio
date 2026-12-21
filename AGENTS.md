# Lectio AI / Sub-Agent 開發規範（AGENTS.md）

本專案採用「主模型監控調度 + Sub-agent 自治執行」模式開發，所有參與本專案的 AI Agent 必須嚴格遵守以下規範。

---

## 1. 嚴格架構邊界（單向依賴規則）

```text
Lectio.Abstractions  (零第三方相依)
        ▲
        ├── Lectio.Parsers.Text
        ├── Lectio.Parsers.OpenSource   (嚴格遵守 MIT / Apache-2.0 / BSD 白名單)
        ├── Lectio.Parsers.Aspose       (跨平台 SkiaSharp，禁止 System.Drawing)
        ├── Lectio.Vision               (OpenAI-Compatible VLM + 併發限流)
        ├── Lectio.Chunking             (格式感知切片，不碰向量庫與 Embedding)
        ├── Lectio.Rag.Abstractions     (官方 MEAI / MEVD 抽象、IDocumentStore、IReranker、管線契約)
        │       ▲
        │       ├── Lectio.Rag          (Ingestion/Retrieval 管線、OpenAI Embedding、HTTP Reranker、InMemory、Fluent DI)
        │       ├── Lectio.Rag.Milvus               (獨立轉接套件：Milvus.Client，依賴 Lectio.Rag)
        │       ├── Lectio.Rag.EntityFrameworkCore  (獨立轉接套件：EF Core Relational，依賴 Lectio.Rag)
        │       └── Lectio.Mcp          (可插拔 MCP 查詢封裝，支援自訂 IRagQueryProvider 或橋接 IRetrievalPipeline)
        └── Lectio.Extensions.DI        (組裝解析/視覺/切片管線與 Fluent DI 入口)
                ▲
        tools/Lectio.Cli                (本機開發驗收工具)
```

- **純元件庫原則**：`src/` 底下絕不引入 Web UI、資料庫 ORM（如 EF Core / Dapper）、特定廠商向量庫 SDK（如 Qdrant / Milvus / PgVector 驅動）或公司內部業務邏輯。
  - **唯一例外：獨立儲存轉接套件**。`Lectio.Rag.Milvus` 可引用 `Milvus.Client`，`Lectio.Rag.EntityFrameworkCore` 可引用 `Microsoft.EntityFrameworkCore.Relational`（不得引用特定資料庫 provider、不附 migration）。其他 `src/` 專案不得引用這兩個套件或其相依。
- **介面隔離**：`Lectio.Abstractions` 維持零第三方相依，絕不得暴露任何 `Aspose.*`、`DocumentFormat.OpenXml`、`ClosedXML` 或 `Microsoft.Extensions.AI` / `VectorData` 型別；官方 AI / 向量抽象統一隔離於 `Lectio.Rag.Abstractions`。

---

## 2. 防 API 幻覺鐵律

1. **禁止憑記憶猜測 API**：撰寫 `.NET 10`、`Aspose.*`、`DocumentFormat.OpenXml`、`PdfPig`、`PDFtoImage` 等程式碼前，必須優先查證：
   - 執行 `dotnet restore` 後，直接檢視本地 `~/.nuget/packages/<package>/<version>/lib/` 下的 `.xml` IntelliSense 文件。
   - 或透過官方文件（如 Microsoft Learn / Context7）確認準確的方法簽章。
2. **編譯器與測試迴圈驗證**：每次修改完畢必須執行 `dotnet build`（已開啟 `TreatWarningsAsErrors`）與對應的 `dotnet test`，未通過前不得宣告完成。

---

## 3. 授權與安全性紅線

### 商業授權檔保護
- 嚴禁將任何 `*.lic` 授權檔寫入程式碼、測試夾具或提交至 Git。
- `Lectio.Parsers.Aspose` 必須支援「無 `.lic` 時以 Evaluation Mode 運作」，並提供條件掛載路徑。

### 開源套件授權白名單（適用 `Lectio.Parsers.OpenSource` 與 `Lectio.Parsers.Text`）
- **允許**：`DocumentFormat.OpenXml` (MIT)、`ClosedXML` (MIT)、`NPOI` (Apache-2.0)、`UglyToad.PdfPig` (Apache-2.0)、`PDFtoImage` (MIT)、`UtfUnknown` (MPL-2.0)。
- **嚴格禁止**：`EPPlus` (v5+ 非免費商用)、`iText` / `itext7` (AGPL)、`FreeSpire` / `Spire.*`、`IronPDF`、`Syncfusion`。

### 跨平台（Linux Docker）紅線
- 嚴禁使用 `System.Drawing.Common`。所有繪圖與渲染必須基於 `SkiaSharp` 或跨平台原生方案。

---

## 4. Sub-Agent 自治執行守則

1. **零提問、零中斷**：執行細部計畫（見 [docs/plans/subplans.md](./docs/plans/subplans.md)）期間不得向使用者提問或中斷等待；遇未明細節依該 SP 的「預設決策邊界」自行拍板，並記錄於回報的 `Decisions` 欄位。
2. **完成後統一按主計畫格式回報**：詳見 [docs/plans/master-plan.md](./docs/plans/master-plan.md)。
