# Lectio 主執行計畫（Master Orchestration Plan）

> **專案定位**：`Lectio` 是一套跨平台 `.NET 10` 通用 RAG 檔案分析、切片與可插拔檢索元件庫（純元件庫 / NuGet SDK，不含業務邏輯、前端網站、特定 ORM 或特定向量資料庫實作），供公司內部私有 Web + API 主專案直接注入使用，同時具備「企業滿血版（Aspose.Total）」與「開源降階版（零授權費）」雙軌解析能力，並於 RAG 層優先採用微軟官方 `Microsoft.Extensions.AI` 與 `Microsoft.Extensions.VectorData` 標準抽象。

---

## 1. 總控運作模式與多模型分層策略

本計畫專為 **「主模型監控調度 + Sub-agent 自治執行」** 工作流設計，透過模型分層避免高階模型額度過快耗盡：

| 角色層級 | 對應 Claude Code 經驗 | Antigravity 建議對應 | 負責職責 |
| :--- | :--- | :--- | :--- |
| **高階中控（Orchestrator）** | Opus | 主對話高階模型（如 Neon / Pro） | 進度監控、派發細部計畫、驗收 Quality Gate、跨模組介面審查、向使用者彙報進度。**禁止親自撰寫大段實作程式碼。** |
| **中階主力（Mid-Tier Builder）** | Sonnet | Sub-agent `flash` 檔位（複雜演算法或棘手 API 才升級至 `pro`） | 執行 80% 以上的核心實作、單元測試、DI 串接與 CLI 工具。 |
| **低階輔助（Fast Worker）** | Haiku | Sub-agent `flash_lite` 檔位 | 查詢本地 NuGet XML 文件整理 API 速查表、產生脫敏測試樣本檔、掃描 Warning 與格式化檢查。 |

### 主模型「動態升級」判斷準則（何時把子任務從低/中階升級）
當主模型審核 Sub-agent 回報或事前評估子任務時，符合以下任一條件，即升級至較高模型處理：
1. **核心契約與高難度演算法**：如 `SP-02`（全專案核心介面）、`SP-05`（HTML 跨欄表格切分 + 表頭注入）、`SP-07`（Aspose 跨平台 SkiaSharp 與複雜 DOM 走訪）。
2. **重試失敗超過 2 次**：同一 Sub-agent 在編譯錯誤或測試失敗迴圈中連續修 2 輪仍未通過。
3. **跨專案設計衝突**：修改需要連動超過 3 個子專案的介面定義。

---

## 2. Sub-agent 自治執行憲法（強制附加於每次派發 Prompt）

主模型每次呼叫 Sub-agent 執行細部計畫時，**必須附上以下鐵律**（詳見專案根目錄 [AGENTS.md](../../AGENTS.md)）：

> [!IMPORTANT]
> **Sub-agent 自治規則（零中斷原則）**
> 1. **嚴禁向使用者提問或暫停等待確認**：遇到規格未明處，優先依據該細部計畫中的「預設決策邊界（Autonomous Defaults）」自行定案，並將所做的假設記錄在回報的 `Decisions` 欄位。
> 2. **防 API 幻覺鐵律**：禁止憑記憶猜測 `.NET 10` 或 `Aspose` / `OpenXML` API；先查本地 `~/.nuget/packages/` 下的 `.xml` 文件或官方文件，寫完立即執行 `dotnet build` 與 `dotnet test` 驗證。
> 3. **授權安全紅線**：開源解析器模組嚴禁引入 `EPPlus`（v5+）、`iText`、`Spire`、`IronPDF`、`Syncfusion` 等商業或 AGPL 套件；絕對禁止將任何 `*.lic` 檔寫入專案或版控。
> 4. **做完才回報**：必須完成建置綠燈與單元測試通過（或明確記錄無法自行排解的阻斷點），最後以下方標準格式回報給主模型。

### Sub-agent 標準回報格式
```markdown
### [SP-XX] 執行回報
- **狀態**：DONE / BLOCKED
- **使用模型層級**：flash_lite / flash / pro
- **新增與修改檔案**：(列出關鍵路徑)
- **自驗收結果**：`dotnet build` (通過/失敗)、`dotnet test` (通過數/總數)
- **自主決策記錄 (Decisions)**：(若有自行拍板的細節)
- **風險 / 需主模型留意事項**：(若無則填無)
```

---

## 3. 執行階段與平行調度架構（DAG）

```mermaid
flowchart TD
    SP01["SP-01: Solution 骨架與驗證環境 (flash)"]
    SP02["SP-02: Lectio.Abstractions 核心契約 (pro / 嚴審)"]
    
    SP03["SP-03: Parsers.Text 純文字與圖片前處理 (flash)"]
    SP04["SP-04: Lectio.Vision GPU 視覺轉接器 (flash)"]
    SP05["SP-05: Lectio.Chunking 智慧切片引擎 (flash -> 複雜升級 pro)"]
    
    SP06["SP-06: Parsers.OpenSource 開源降階版 (flash)"]
    SP07["SP-07: Parsers.Aspose 企業滿血版 (pro)"]
    
    SP08["SP-08: Extensions.DI 與 Lectio.Cli (flash)"]
    SP09["SP-09: 黃金測試集、雙軌驗證與 Docker (flash + flash_lite)"]
    SP10["SP-10 (選配): Lectio.Mcp 查詢協議封裝 (flash)"]

    SP11["SP-11: Lectio.Rag.Abstractions 官方標準契約 (pro / 嚴審)"]
    SP12["SP-12: Lectio.Rag 管線、Embedding、Reranker 與 InMemory (flash)"]
    SP13["SP-13: RAG DI 整合、MCP 橋接與全鏈路 E2E 驗證 (flash)"]

    SP01 --> SP02
    SP02 --> SP03
    SP02 --> SP04
    SP02 --> SP05
    SP02 --> SP06
    SP02 --> SP07
    SP03 --> SP08
    SP04 --> SP08
    SP05 --> SP08
    SP06 --> SP08
    SP07 --> SP08
    SP08 --> SP09
    SP08 -.-> SP10
    SP02 --> SP11
    SP11 --> SP12
    SP12 --> SP13
    SP08 --> SP13
    SP10 --> SP13

    SP14["SP-14: Lectio.Rag.Milvus (pro)"]
    SP15["SP-15: Lectio.Rag.EntityFrameworkCore (flash)"]
    PKGA["施工包 A: SP-16/17 解析側 (flash)"]
    PKGB["施工包 B: SP-16～19 RAG 側 (pro)"]
    CONV["收斂包: 刪庫整合測試、E2E、README、0.2.0 (flash)"]
    SP13 --> SP14
    SP13 --> SP15
    SP13 --> PKGA
    SP13 --> PKGB
    SP14 --> CONV
    SP15 --> CONV
    PKGA --> CONV
    PKGB --> CONV

    SP20["SP-20: 章節存取與命中對應 (中控)"]
    SP21["SP-21: 實機驗證結果與部署注意事項文件 (中控)"]
    CONV --> SP20
    CONV --> SP21
    SP22["SP-22: PDF 圖文混合頁 Vision 候選偵測 (中控)"]
    CONV --> SP22
```

> **調度效率關鍵**：`SP-02` 通過主模型驗收 Gate 後，**`SP-03`、`SP-04`、`SP-05`、`SP-06`、`SP-07` 五個細部計畫完全零互相依賴**，主模型可依資源狀況分批（建議一次 2～3 個）**平行派發 Sub-agent** 同步開發！

---

## 4. 主計畫進度追蹤與驗收 Gate

細部實作規格請見 [subplans.md](./subplans.md)。

| 階段 | 細部計畫 | 建議模型 | 平行群組 | 主模型驗收 Gate（進下一階段前必查） | 狀態 |
| :--- | :--- | :--- | :---: | :--- | :---: |
| **Phase 0** | **SP-01**：Solution 骨架與規範 | `flash` | A | `dotnet build` 空殼綠燈、`Directory.Packages.props` 與 `AGENTS.md` 就位 | `[x]` |
| **Phase 0** | **SP-02**：`Lectio.Abstractions` | `pro` (或中控嚴審) | B | 零第三方相依、無洩漏 Aspose 型別、視覺渲染支援延遲與可選降級 | `[x]` |
| **Phase 1** | **SP-03**：`Lectio.Parsers.Text` | `flash` | C (可平行) | Big5 / UTF-8 測試通過、圖片前處理串接介面正確 | `[x]` |
| **Phase 1** | **SP-04**：`Lectio.Vision` | `flash` | C (可平行) | OpenAI 相容呼叫 + 併發限流 (`SemaphoreSlim`) Mock 測試通過 | `[x]` |
| **Phase 1** | **SP-05**：`Lectio.Chunking` | `flash` (視難度升 `pro`) | C (可平行) | Excel 表頭注入、HTML `<table>` 切分補 `<thead>`、章節繼承全數通過 | `[x]` |
| **Phase 2** | **SP-06**：`Lectio.Parsers.OpenSource` | `flash` | D (可平行) | 套件授權白名單稽核通過、Word/Excel/PPT/PDF 全測通過 | `[x]` |
| **Phase 2** | **SP-07**：`Lectio.Parsers.Aspose` | `pro` | D (可平行) | 無 `.lic` 可於 Evaluation Mode 跑通、有 `.lic` 邏輯正確、無 `System.Drawing` | `[x]` |
| **Phase 3** | **SP-08**：`Extensions.DI` + `Cli` | `flash` | E | 支援 `.UseAsposeParsers()` / `.UseOpenSourceParsers()` 一行切換、CLI 吐出預期報告 | `[x]` |
| **Phase 3** | **SP-09**：黃金測試集與跨平台驗證 | `flash` + `flash_lite` | F | 全 Solution `dotnet test` 全綠、CLI 實測樣本 Markdown 品質過關、`dotnet pack` 成功 | `[x]` |
| **選配** | **SP-10**：`Lectio.Mcp` | `flash` | G | 僅定義 `IRagQueryProvider` + 薄層 MCP 端點，無綁定特定向量庫 | `[x]` |
| **Phase 4** | **SP-11**：`Lectio.Rag.Abstractions` | `pro` (或中控嚴審) | H | 採用官方 MEAI / MEVD 抽象、`Lectio.Abstractions` 維持零第三方相依、定義 `IDocumentStore` / `IReranker` / 管線契約 | `[x]` |
| **Phase 4** | **SP-12**：`Lectio.Rag` | `flash` | I | OpenAI Embedding + HTTP Reranker 併發限流與降級測試通過、Ingestion/Retrieval 管線與 InMemory 儲存全綠 | `[x]` |
| **Phase 4** | **SP-13**：RAG DI、MCP 橋接與全鏈路 E2E | `flash` | J | `AddLectioRag()` 與 `Lectio.Mcp` 橋接無循環依賴、黃金集跑通「解析→入庫→檢索→ReRank→MCP」且 `dotnet pack` 成功 | `[x]` |
| **Phase 5** | **SP-14**：`Lectio.Rag.Milvus` | `pro` | K (可平行) | 過濾轉譯與映射單元測試通過；Milvus 2.4 與 2.6 實機整合測試通過 | `[ ]` Milvus 2.4 與 v3 實機通過（整合方回報），2.6 待驗證 |
| **Phase 5** | **SP-15**：`Lectio.Rag.EntityFrameworkCore` | `flash` | K (可平行) | InMemory 與 SQLite 通過同一組契約測試，套件不含 provider 與 migration | `[x]` |
| **Phase 5** | **SP-16**：入庫進度回報 | 施工包 A＋B | K (可平行) | 階段順序、百分比遞增、失敗即停、取消不回報 `Completed` | `[x]` |
| **Phase 5** | **SP-17**：有型別的錯誤 | 施工包 A＋B | K (可平行) | 每個錯誤碼至少一個測試，訊息不含文件內容 | `[x]` |
| **Phase 5** | **SP-18**：刪除整個知識庫 | 施工包 B＋收斂包 | L | 可重入、跨庫隔離；InMemory 與 Milvus 各一個測試 | `[x]` |
| **Phase 5** | **SP-19**：多值過濾與 Embedding 附加屬性 | 施工包 B | K (可平行) | 未提供附加屬性時請求本文不變 | `[x]` |
| **Phase 6** | **SP-20**：章節存取與命中對應 | 中控直接施工 | M | 命中帶 `SectionIndex`；`ListSectionsAsync`／`GetSectionByIndexAsync` 於 InMemory 與 SQLite 共用契約測試；重複標題黃金測試；0.2.0 形狀 Milvus 集合可讀取 | `[x]` |
| **Phase 6** | **SP-21**：0.2.0 實機驗證結果與部署注意事項文件 | 中控直接施工 | M | README 與交接文件第 5、6 節更新 | `[x]` |
| **Phase 7** | **SP-22**：PDF 圖文混合頁的 Vision 候選偵測（Aspose） | 中控直接施工 | M | 預設行為不變；純文字、掃描、點陣、向量圖表、線條／框線表格各有測試；已知誤判／漏判有測試與文件 | `[x]` |

---

## 5. 主模型對使用者的進度回報節奏

主模型每完成一個 Phase（或一個平行群組）才向使用者做一次精簡進度回報，不打斷執行節奏：
1. **本階段完成清單**（對應 SP 編號與測試通過率）
2. **關鍵品質摘要**（例如：解析後的 Markdown 預覽重點、是否有觸發模型升級）
3. **下一步即將派發的 Sub-agent 清單**
