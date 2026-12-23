# Lectio

跨平台 `.NET 10` 通用 RAG 檔案分析、視覺理解轉接與結構感知切片元件庫（純元件庫 / NuGet SDK）。

## 設計目標

- **統一檔案解析契約**：將 Word、Excel、PowerPoint、PDF、圖片與純文字統一轉為乾淨的結構化中間模型（Markdown + HTML 複雜表格 + 來源溯源 Metadata）。
- **雙解析引擎架構**：
  - **企業滿血版（`Lectio.Parsers.Aspose`）**：支援 Aspose.Total（舊版二進位格式、Excel 公式重算、Chart 與投影片整頁轉圖，以及 PDF 圖文混合頁的 Vision 候選偵測），授權檔透過環境變數/路徑於執行期掛載。
  - **開源降階版（`Lectio.Parsers.OpenSource`）**：完全採用 MIT / Apache-2.0 / BSD 安全授權套件，零付費授權即可獨立運作。
- **GPU 視覺理解轉接（`Lectio.Vision`）**：透過標準 OpenAI-Compatible API 銜接內部 `vLLM` / `SGLang` 視覺模型，內建併發限流保護線上推論資源。
- **格式感知智慧切片（`Lectio.Chunking`）**：支援章節階層繼承、Excel 強制表頭注入、合併儲存格 HTML `<table>` 保護與 PowerPoint 單頁語意切片。
- **RAG 管線（`Lectio.Rag`）**：以官方 `Microsoft.Extensions.AI` / `Microsoft.Extensions.VectorData` 抽象串接入庫與檢索，向量庫與文件庫皆可抽換；入庫進度回報、有型別錯誤碼、整庫刪除、多值過濾，以及從檢索命中取回整個來源章節（`SectionIndex`）。
- **儲存實作套件**：`Lectio.Rag.EntityFrameworkCore`（資料庫無關的文件庫）、`Lectio.Rag.Milvus`（Milvus 向量庫，2.4 與 v3 已實機驗證，2.6 未驗證）。核心套件不綁特定資料庫或向量庫。

## 目錄結構

```text
Lectio/
├── docs/plans/            # 主計畫 (master-plan.md) 與細部計畫 (subplans.md)
├── docs/releases/         # 各版公開 API 異動清單與整合交接文件
├── src/                   # 核心元件庫專案（可打包成 NuGet）
│   ├── Lectio.Abstractions            # 解析／切片／錯誤碼契約（零第三方相依）
│   ├── Lectio.Parsers.*               # Text / OpenSource / Aspose 解析器
│   ├── Lectio.Vision, Lectio.Chunking # 視覺轉接、切片
│   ├── Lectio.Extensions.DI           # AddLectio() 組裝入口
│   ├── Lectio.Rag.Abstractions        # MEAI / MEVD 之上的管線與儲存契約
│   ├── Lectio.Rag                     # 入庫／檢索管線、Embedding、Reranker、InMemory
│   ├── Lectio.Rag.EntityFrameworkCore # 可持久保存的 IDocumentStore
│   ├── Lectio.Rag.Milvus              # Milvus 向量庫
│   └── Lectio.Mcp                     # MCP 查詢封裝
├── tools/                 # 本機開發驗收用 CLI（Lectio.Cli）
├── tests/                 # 單元測試、整合測試與脫敏黃金測試集 (fixtures/)
├── deploy/                # 跨平台 Linux Docker 與 CJK 字型部署範本
├── AGENTS.md              # AI / Sub-agent 開發規範與防幻覺查證守則
├── Directory.Build.props  # 全專案共用 .NET 10 建置設定
└── Directory.Packages.props # 中央套件版本管理
```

## 開發計畫與規範

- 總控計畫：[docs/plans/master-plan.md](./docs/plans/master-plan.md)
- 細部計畫（SP-01 ～ SP-22）：[docs/plans/subplans.md](./docs/plans/subplans.md)
- AI 開發與防幻覺規範：[AGENTS.md](./AGENTS.md)
- 版本異動：[0.2.0](./docs/releases/0.2.0.md)、[0.2.1](./docs/releases/0.2.1.md)、[0.2.2](./docs/releases/0.2.2.md)；整合交接：[0.2.0-handoff.md](./docs/releases/0.2.0-handoff.md)、[0.2.2-handoff.md](./docs/releases/0.2.2-handoff.md)（PDF 圖文混合頁接線）

## 快速開始

```csharp
using Lectio.Rag.Abstractions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

services.AddLectio()
    .UseTextParsers()
    .UseOpenSourceParsers()
    .UseDefaultChunker();

services.AddLectioRag(o => o.CollectionName = "lectio_chunks")
    .UseInMemoryStores()                       // 正式環境改用 UseEfDocumentStore / UseMilvusVectorStore 等
    .UseOpenAiCompatibleEmbedding(o =>
    {
        o.Endpoint = "http://localhost:8000/v1";
        o.Model = "text-embedding-3-small";
    });
```

```csharp
// ingestion 為注入的 IIngestionPipeline，retrieval 為 IRetrievalPipeline
await using FileStream file = File.OpenRead("handbook.docx");
IngestionResult ingested = await ingestion.IngestAsync(
    file,
    new IngestionRequest
    {
        DocumentId = "doc-1",
        KnowledgeBaseId = "kb-1",
        FileName = "handbook.docx",
        Metadata = new Dictionary<string, string> { ["category"] = "hr" },
    },
    cancellationToken);

RetrievalResult found = await retrieval.RetrieveAsync(
    new RetrievalRequest { Query = "特休怎麼算", KnowledgeBaseId = "kb-1", TopK = 5 },
    cancellationToken);

foreach (RetrievalHit hit in found.Hits)
{
    Console.WriteLine($"{hit.FileName} {hit.FinalScore:F3}: {hit.Content}");
}
```

需要命中所屬的完整章節時，見「章節存取」。

## PDF 圖文混合頁的 Vision 候選（`Lectio.Parsers.Aspose`）

`AsposePdfParser` 一律把文字過少的頁面（掃描頁）標為 `NeedsVisionFallback`。開啟圖形偵測後，**文字足夠、但含有點陣圖片或向量圖形**的頁面也會被標記，交給既有的 Vision 流程（延遲的 `PageImageProvider`，只有被標記的頁面才會轉圖）。預設關閉，未開啟時輸出與 0.2.1 相同。

```csharp
services.AddLectio()
    .UseAsposeParsers(configureParser: options =>
    {
        options.PdfGraphics.Mode = AsposePdfGraphicsDetection.All;               // RasterImages | VectorGraphics
        options.PdfGraphics.MixedPageVisionTaskType = VisionTaskType.PdfPageToMarkdown; // 或 ChartSummary
    })
    .UseOpenAiVision(/* 既有的 Vision 設定 */);

// 送 Vision 仍需在請求開啟：new ParseRequest("report.pdf") { EnableVision = true }
```

判斷方式（幾何規則，不呼叫 LLM）：

| 訊號 | 條件（預設值） | 理由代碼 |
| --- | --- | --- |
| 文字過少 | 既有的 `PdfMinCharactersPerPage`／`PdfScannedTextDensityThreshold` | `low-text` |
| 點陣圖片 | 單張圖片佔頁面面積 ≥ `MinImageAreaRatio`（0.05）；文字足夠的頁面上佔 ≥ `BackgroundImageAreaRatio`（0.9）的圖片視為背景，不計 | `raster-image` |
| 曲線／斜線 | 非線條路徑的曲線與斜線段合計 ≥ `MinComplexSegments`（5），且面積合計 ≥ `MinVectorAreaRatio`（0.02） | `vector-paths` |
| 長條 | 有填色、共用底邊（或左邊）且長度至少 `MinBarShapes`（3）種的矩形，面積合計 ≥ `MinVectorAreaRatio` | `vector-bars` |
| 向量元素過多 | 超過 `MaxVectorElements`（20000）即停止檢查並標記 | `vector-dense` |

- 一律忽略：厚度 ≤ `LineMaxThickness`（3pt）的路徑（分隔線、底線、座標軸、格線、以細矩形畫的框線），以及只描邊、全為水平垂直線段的外框（表格儲存格、文字框）。表頭底色與斑馬紋列寬度一致，不會被當成長條。
- 被標記代表「可能需要視覺理解」，**不代表一定是圖表**。
- 接線步驟（設定檔繫結、取得候選頁與失敗判斷、入庫時的 metadata 限制、上線前驗證）見 [0.2.2-handoff.md](./docs/releases/0.2.2-handoff.md)。
- 掃描頁的 `VisionTaskType` 維持 `PdfPageToMarkdown`；因圖形而標記的頁面使用 `MixedPageVisionTaskType`。
- 開啟時，文件 metadata 會多 `pdfGraphicsDetection`（啟用的模式），有頁面被標記時另有 `pdfVisionCandidates`，例如 `2:low-text;5:raster-image;7:vector-paths+vector-bars`。常數為 `AsposePdfParser.GraphicsDetectionMetadataKey`／`VisionCandidatesMetadataKey`。
- 偵測失敗時加一則警告，該頁不因圖形而標記；Vision 呼叫或轉圖失敗沿用既有行為，只留警告，不會填入 `VisionDescription`。取消會拋出 `OperationCanceledException`。
- 門檻值不合法（例如比例大於 1）時，`ParseAsync` 拋 `InvalidOperationException`。

已知誤判與漏判：

- **誤判**：大型裝飾曲線（圓形、波浪底紋）、兩個以上圓角文字框、含斜線箭頭的版面裝飾；未授權 Aspose.Words 匯出的 PDF 會帶浮水印圖片而被判為 `raster-image`；頁首頁尾的大型 logo 或照片也會被判為 `raster-image`。
- **漏判**：只描外框、不填色的長條圖；點數很少的折線圖（少於 6 點）；面積小於門檻的小圖；以掃描疊加 OCR 文字層的頁面中的圖（整頁圖片被視為背景）；色塊大小一致的熱度圖或甘特圖。
- 文字以路徑繪製（字型轉外框）的頁面，抽不到文字，走既有掃描頁判斷。
- 只檢查 GraphicsAbsorber 回傳的路徑幾何，不讀顏色；Form XObject 內的元素會遞迴檢查，但未以真實文件驗證座標換算。
- 測試樣本都在 Evaluation Mode 下產生與解析；Evaluation Mode 下 PDF 超過 4 頁會被截斷（既有行為）。

## Milvus 向量儲存（`Lectio.Rag.Milvus`）

以 `Milvus.Client` 直接實作 `VectorStore`，目標版本為 Milvus 2.4 與 2.6。位址與帳密一律由主專案的設定提供：

```csharp
using Lectio.Rag;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

public static class MilvusSetup
{
    public static IServiceCollection AddRag(this IServiceCollection services, IConfiguration configuration)
    {
        // ILectioPipeline、Embedding 與 IDocumentStore 另行註冊。
        services
            .AddLectioRag(options =>
            {
                options.CollectionName = "lectio_chunks";
                options.VectorDimensions = 2560; // 與 Embedding 模型一致
            })
            .UseMilvusVectorStore(options =>
            {
                IConfigurationSection milvus = configuration.GetRequiredSection("Milvus");
                options.Host = milvus["Host"]!; // 只填主機名稱或 IP
                options.Port = milvus.GetValue("Port", 19530);
                options.UseSsl = milvus.GetValue("UseSsl", false);
                options.Database = milvus["Database"];
                options.Username = milvus["Username"];
                options.Password = milvus["Password"]; // 或改設 options.Token，兩者擇一
            });

        return services;
    }
}
```

| 設定 | 預設值 |
| --- | --- |
| `Port`／`UseSsl` | `19530`／`false` |
| `DistanceFunction`／`IndexKind` | `CosineSimilarity`／`Hnsw`（另支援 `Flat`） |
| `HnswM`／`HnswEfConstruction`／`HnswEfSearch` | `16`／`200`／`64` |
| `MaxIdentifierLength`／`MaxTextLength` | `1024`／`65535`（UTF-8 位元組） |
| `BatchSize` | `500` |
| `SearchConsistencyLevel` | `Strong` |
| `RequestTimeout`／`LoadTimeout` | 60 秒／5 分鐘 |

`LectioVectorStoreOptions` 若有指定 `DistanceFunction` 或 `IndexKind`，以該值為準。

### Milvus 的限制

- 只接受 `LectioVectorRecord`，不是通用的 record 連接器。
- 欄位長度以 UTF-8 位元組計算，一個中文字通常占 3 個。識別類欄位（各種 ID、`FileName`、`DocumentKind`、`SheetName`）上限為 `MaxIdentifierLength`，文字類欄位（`Content`、`ContextHeader`、`HeadingPath`、`MetadataJson`）上限為 `MaxTextLength`。超過時拋出 `LectioException`，不會截斷。
- 長度設定只在建立 collection 時生效，修改後不會變更既有 collection。
- 單次查詢的 `top + skip` 最大為 16384。
- 只建立向量索引，不建立純量索引或 full-text 索引。
- 過濾支援字串與整數欄位的 `==`、`&&`、`||`，以及多值 `Contains`（any-of）。其他運算式拋出 `NotSupportedException`。
- `SectionIndex`（0.2.1 新增）是選用欄位：新建的 collection 才有；0.2.0 建立的 collection 照常讀寫，讀回的 `SectionIndex` 為 `null`。

### Milvus 實機測試

實機驗證狀態（`Milvus.Client` 3.0.1；結果由整合方於 2026-12-21 回報，本 repo 的 CI 沒有 Milvus）：

| 對象 | 狀態 |
| --- | --- |
| Milvus 2.4 | 通過：完整生命週期、刪除知識庫 |
| Milvus v3（TLS，`UseSsl = true`，Port 為伺服器實際對外的 gRPC 埠） | 通過：完整生命週期、刪除知識庫 |
| PostgreSQL（Npgsql）＋ EF 文件儲存 | 通過：入庫 → 檢索 → 刪除知識庫 |
| Milvus 2.6 | **未驗證** |
| 大量 `DocumentId` any-of 過濾的效能與運算式長度上限 | **未驗證** |
| 長文件的批次寫入 | **未驗證** |
| `SectionIndex` 欄位的寫入與讀回（0.2.1） | **未在實機驗證**，整合測試已涵蓋，請重跑 |

設定環境變數後執行整合測試；未設定的變數，對應測試會顯示為略過。位址可寫 `host:port`、`http://host:port`，或 `https://host:port`（啟用 TLS）：

```bash
export LECTIO_TEST_MILVUS_2_4=http://localhost:19530       # 可只設定其中一個版本
export LECTIO_TEST_MILVUS_2_6=https://milvus.example:443   # https 代表以 TLS 連線
export LECTIO_TEST_MILVUS_TOKEN=username:password          # 伺服器需要驗證時才設定
dotnet test tests/Lectio.Rag.Milvus.Tests
```

測試會建立名稱為 `lectio_test_` 開頭的暫時 collection，結束時刪除。

### 經過 HTTP proxy 時

gRPC 需要 HTTP/2，經過 HTTP proxy 時 .NET 無法建立連線，會失敗並出現 `RpcException` 或 `Unable to get subchannel from HttpRequestMessage`。Milvus 主機在內網時，讓它不經過 proxy：`NO_PROXY` 要**同時**列出完整主機名稱與 `.網域` 後綴。.NET 只比對完全相同的名稱或以 `.` 開頭的後綴，只寫網域本身不會涵蓋子網域。

```bash
export NO_PROXY=milvus.corp.example,.corp.example
```

### 改用社群連接器（Milvus 2.6 以上）

Milvus 2.6 以上也可以改用預覽版套件 `CommunityToolkit.VectorData.Milvus`：

```bash
dotnet add package CommunityToolkit.VectorData.Milvus --version 1.1.2-preview
```

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

public static class CommunityMilvusSetup
{
    public static IServiceCollection AddRagWithCommunityMilvus(this IServiceCollection services, IConfiguration configuration)
    {
        IConfigurationSection milvus = configuration.GetRequiredSection("Milvus");

        services.AddLectioRag(options => options.VectorDimensions = 2560);

        // 這個方法本身就會註冊 VectorStore，不需要再呼叫 UseVectorStore。
        services.AddMilvusVectorStore(
            host: milvus["Host"]!,
            username: milvus["Username"]!,
            password: milvus["Password"]!,
            port: milvus.GetValue("Port", 19530),
            https: milvus.GetValue("UseSsl", true),
            database: milvus["Database"]);

        return services;
    }
}
```

不要使用 `UseVectorStore<MilvusVectorStore>()`：`MilvusVectorStore` 的建構子需要一個 `bool` 參數，DI 容器無法建立它。

| | `Lectio.Rag.Milvus` | `CommunityToolkit.VectorData.Milvus` 1.1.2-preview |
| --- | --- | --- |
| Milvus 版本 | 2.4、2.6 | 2.6 以上 |
| SDK | `Milvus.Client` | `Milvus.Client.V2` |
| Record 型別 | 只限 `LectioVectorRecord` | 任意 record |
| TLS 預設 | 關閉 | 開啟 |
| 未指定索引時 | HNSW | Milvus 的 AUTOINDEX |
| `null` 的保存方式 | 哨兵值 | nullable 欄位 |
| `string[]` 的保存方式 | JSON 字串 | 陣列欄位 |
| Full-text／關鍵字混合搜尋 | 無 | BM25（`LectioRetrievalPipeline` 不會使用） |
| 過濾 | `==`、`&&`、`\|\|`、any-of | 另支援 `!=`、大小比較、`!`、陣列包含 |

兩者的儲存格式不同，**不能共用同一個 collection**。切換時請使用新的 `CollectionName`，並重新入庫所有文件。

## EF Core 文件儲存（`Lectio.Rag.EntityFrameworkCore`）

文件主檔、章節與 chunk ID 對應由 `IDocumentStore` 持久保存。套件只提供實體與模型設定，**不附 migration、不呼叫 `EnsureCreated`**；資料表由主專案併入自己的 `DbContext`，並由主專案產生與套用 migration。

```csharp
using Lectio.Rag.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // schema 為 null 時用 provider 預設；表名為 {tablePrefix}documents / sections / chunks
        modelBuilder.ApplyLectioDocumentStore(schema: "rag", tablePrefix: "lectio_");
    }
}
```

```csharp
services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString)); // 或 UseSqlite 等任何 provider
services.AddLectioRag().UseEfDocumentStore<AppDbContext>();
```

```bash
dotnet ef migrations add AddLectioDocumentStore
dotnet ef database update
```

注意事項：

- 每次操作以 `IServiceScopeFactory` 開新 scope 取得 `TContext`，因此 store 為 singleton，**不參與呼叫端的交易**，也不會連帶儲存呼叫端 `DbContext` 未提交的變更。需要啟用連線重試時，直接在 provider 設定執行策略即可。
- `DocumentId` 長度上限為 256 字元（chunk ID 為 512）。
- 寫入時會移除字串中的 NUL（`\0`）字元，PostgreSQL 的文字欄位不接受它。
- `Metadata`、`Warnings`、`HeadingPath` 以 JSON 字串欄位保存，PostgreSQL 與 SQLite 皆可使用；時間以 UTC 保存。
- 與 InMemory 實作共用同一組契約測試（`tests/Lectio.Rag.EntityFrameworkCore.Tests`）。

## 入庫進度回報

`IngestAsync` 有接受 `IProgress<IngestionProgress>` 的多載；`ILectioPipeline.ProcessAsync` 也有對應的 `IProgress<PipelineProgress>` 多載（解析與切塊階段）。

| 階段 | 整體百分比 |
| :--- | :--- |
| `Reading` | 0 ～ 5 |
| `Parsing` | 5 ～ 30 |
| `Chunking` | 30 ～ 35 |
| `Embedding` | 35 ～ 85 |
| `Indexing` | 85 ～ 99 |
| `Completed` | 100 |

```csharp
var progress = new Progress<IngestionProgress>(p =>
    Console.WriteLine($"{p.DocumentId} {p.Stage} {p.Percent:F0}% ({p.Processed}/{p.Total})"));

IngestionResult result = await ingestion.IngestAsync(file, request, progress, cancellationToken);
```

```csharp
services.AddLectioRag()
    .ConfigureIngestion(o =>
    {
        o.ProgressBatchSize = 32;   // 提供 progress 時，每批送出的 chunk 數
        o.ProgressConcurrency = 4;  // 同時進行的 embedding 批次數
    });
```

- `Progress<T>` 以 `SynchronizationContext` 或執行緒池非同步派送回呼，**順序由接收端負責**（需要嚴格順序時，實作自己的同步 `IProgress<T>`）。管線端送出的百分比與階段保證不遞減。
- 未提供 progress 時，所有 chunk 以單次 embedding 呼叫送出（與 0.1 相同）；有 progress 時才分批，每批回報一次。
- 回報端拋出的例外會被記錄並忽略，不會中斷入庫；失敗或取消後不再回報，也不會送出 `Completed`。

## 錯誤碼

管線將可預期的失敗以 `LectioException` 擲出，含穩定的 `Code`（`LectioErrorCodes` 常數）、`IsTransient`（是否值得重試）與發生的 `Stage`。訊息為英文技術描述，**不含文件內容與檔名**，在地化請由呼叫端依 `Code` 處理；原始例外保留在 `InnerException`。取消仍為 `OperationCanceledException`；參數錯誤（`ArgumentException` 系列）與用法錯誤（`NotSupportedException`）不會被包裝。

| Code | 意義 | transient | 常見 Stage |
| :--- | :--- | :--- | :--- |
| `unsupported_format` | 無副檔名，或沒有解析器支援該副檔名 | 否 | `Parsing` |
| `file_too_large` | 超過 `MaxFileSizeBytes` | 否 | `Reading` |
| `password_protected` | 加密 PDF／Office、受保護而無法讀取的活頁簿，或密碼錯誤 | 否 | `Parsing` |
| `corrupted_file` | 檔案毀損或內容與副檔名不符 | 否 | `Parsing` |
| `empty_content` | 解析後沒有可索引的內容（0 個 chunk） | 否 | `Chunking` |
| `parse_failed` | 其他未分類的解析、切片或讀取串流失敗 | 讀取輸入串流時 IO 失敗為是，其餘否 | `Reading`、`Parsing`、`Chunking` |
| `vision_unavailable` | 視覺呼叫全部失敗，且文件沒有其他可用文字 | 逾時、網路、429、5xx 為是 | `Parsing` |
| `embedding_unavailable` | Embedding 服務逾時、無法連線、429 或 5xx | 是 | `Embedding` |
| `embedding_failed` | Embedding 其他失敗（含回傳向量數與輸入不符） | 否 | `Embedding` |
| `vector_store_unavailable` | 向量庫逾時或無法連線 | 是 | `Indexing`、`Searching`、`Deleting` |
| `vector_store_failed` | 向量庫其他失敗 | 否 | `Indexing`、`Searching`、`Deleting` |
| `document_store_failed` | 文件庫失敗 | 依例外鏈中的 `DbException.IsTransient`、逾時與網路例外判定 | `Indexing`、`Deleting` |

Reranker 沿用既有行為：設定 `HttpRerankerOptions.FallbackToOriginalOrderOnFailure = true` 時，失敗會記錄警告並退回向量排序；**預設為 `false`**，失敗時原例外（如 `HttpRequestException`）直接外拋，不包裝為 `LectioException`。

```csharp
try
{
    await ingestion.IngestAsync(file, request, progress, cancellationToken);
}
catch (LectioException ex) when (ex.IsTransient)
{
    // 排入重試；ex.Stage 可用於記錄失敗位置
}
catch (LectioException ex)
{
    string userMessage = ex.Code switch
    {
        LectioErrorCodes.PasswordProtected => "檔案需要密碼",
        LectioErrorCodes.UnsupportedFormat => "不支援的檔案格式",
        LectioErrorCodes.FileTooLarge => "檔案過大",
        LectioErrorCodes.CorruptedFile or LectioErrorCodes.EmptyContent => "檔案毀損或沒有內容",
        _ => "處理失敗",
    };
    Console.WriteLine($"{userMessage} ({ex.Code}, {ex.Stage})");
}
```

## 刪除整個知識庫

```csharp
await ingestion.DeleteKnowledgeBaseAsync("kb-1", collectionName: null, cancellationToken);
```

- 逐文件刪除：先刪向量，成功後才刪文件紀錄與章節；文件清空後，再以 `KnowledgeBaseId` 過濾清掃集合中前次入庫中斷留下的孤兒向量，最後清除文件庫的知識庫紀錄。
- **可重入**：中途失敗會拋 `LectioException`（`Stage = Deleting`），再呼叫一次即完成剩餘清理；知識庫不存在時為 no-op。
- 只清指定的集合（`collectionName`，預設為設定的集合）。文件庫不記錄文件所屬的集合名稱，因此入庫到多個集合時，需對每個集合各呼叫一次。
- 向量庫不支援過濾式讀取時，略過孤兒清掃並記錄警告。
- 另外可用 `IDocumentStore.ListDocumentsAsync(knowledgeBaseId, skip, take)` 分頁列出知識庫內的文件。

## 章節存取

檢索命中的 `hit.Source.SectionIndex` 是來源章節的序號（0 起算），可用來取回整個章節，即使兩個章節的標題或 `HeadingPath` 相同也不會混淆：

```csharp
RetrievalHit hit = result.Hits[0];
if (hit.Source.SectionIndex is int sectionIndex)
{
    StoredSectionRecord? section = await documentStore.GetSectionByIndexAsync(hit.DocumentId, sectionIndex, cancellationToken);
}

// 只列出章節摘要，不讀取內容
IReadOnlyList<StoredSectionSummary> sections = await documentStore.ListSectionsAsync(hit.DocumentId, cancellationToken);
```

- `ListSectionsAsync` 依 `SectionIndex` 排序，回傳 `PageOrSheetKey`、`Title`、`HeadingPath`、頁碼／投影片／工作表與 `ContentLength`；文件不存在時回空清單。EF 實作只查詢章節資料表，內容欄位只在資料庫內計算長度，不會傳回。
- `ContentLength` 在 InMemory 為 `string.Length`；資料庫實作為 provider 的字元數，BMP 以外的字元（例如 emoji）計法可能不同。
- 以下情況 `SectionIndex` 為 `null`，請改用 `GetSectionAsync(documentId, pageOrSheetKey)` 或 `HeadingPath`：
  - 0.2.1 以前入庫的資料：需要此欄位時請重新入庫。Milvus 舊 collection 必須**改用新的 `CollectionName`**（或刪除後重建）並重新入庫，才會有這個欄位。
  - 自訂的 `IDocumentChunker` 沒有設定 `ChunkSourceMetadata.SectionIndex`。
- `LectioVectorRecord` 的 schema 多了 `SectionIndex`。內建 InMemory 與 `Lectio.Rag.Milvus` 能讀取沒有此欄位的舊集合；其他 MEVD 連接器（包含社群 Milvus 連接器）遇到舊集合的行為取決於該連接器，升級前請先測試，必要時改用新集合。
- `IDocumentStore.ListSectionsAsync`／`GetSectionByIndexAsync` 的預設實作拋 `NotSupportedException`，自訂實作需補上；內建 InMemory 與 EF 實作已支援。

## 多值過濾

```csharp
RetrievalResult result = await retrieval.RetrieveAsync(new RetrievalRequest
{
    Query = "報銷流程",
    KnowledgeBaseId = "kb-1",
    Filters = new Dictionary<string, string> { ["lang"] = "zh" },   // 單值（沿用）
    AnyOfFilters = new Dictionary<string, IReadOnlyList<string>>
    {
        ["category"] = ["hr", "finance"],           // 自訂 metadata：命中任一值
        ["FileName"] = ["a.docx", "b.docx"],        // 內建欄位：下推至向量庫
    },
    RecallTopK = 100,
});
```

- 不同鍵之間為 AND，同一鍵的多個值為 OR；與 `Filters` 併用時亦為 AND。空清單代表不可能命中，直接回傳空結果。
- 內建欄位（`KnowledgeBaseId`、`DocumentId`、`FileName`、`DocumentKind`、`SheetName`、`PageNumber`、`SlideNumber`、`ChunkIndex`）下推至向量庫過濾。
- **自訂 metadata 是召回後比對**：命中率低時，實際結果可能少於 `TopK`；可調高 `RecallTopK` 增加候選數。

## Embedding 附加屬性

`IngestionRequest.EmbeddingProperties` 與 `RetrievalRequest.EmbeddingProperties` 經 `EmbeddingGenerationOptions.AdditionalProperties` 傳給 embedding 產生器；`OpenAiCompatibleEmbeddingGenerator` 會把它們併入請求本文最上層（支援巢狀物件與陣列），例如 OpenAI 相容 API 的 `user`，或 LiteLLM 的 `metadata`。

```csharp
var request = new IngestionRequest
{
    DocumentId = "doc-1",
    FileName = "handbook.docx",
    EmbeddingProperties = new Dictionary<string, object?>
    {
        ["user"] = "user-42",
        ["metadata"] = new Dictionary<string, object?> { ["tags"] = new[] { "ingest", "hr" } },
    },
};
```

- 保留欄位 `model`、`input`、`dimensions`、`encoding_format` 不可覆寫，衝突時拋 `ArgumentException`。
- 未提供時，傳給產生器的 options 為 `null`，請求本文與 0.1 逐位元組相同。
- 自訂的 `IEmbeddingGenerator` 會在 `options.AdditionalProperties` 收到相同內容。

## 注意事項

- 覆寫入庫（`OverwriteExisting = true`）會在新向量準備好後才刪除舊向量，但**刪除舊向量之後若寫入失敗**，該文件暫時查不到；重新入庫即恢復。新寫入的部分向量會被補償刪除。

## 0.2.1 → 0.2.2 升級

只新增成員，預設行為不變，既有程式碼不需修改。

- 新增：`AsposeParserOptions.PdfGraphics`（`AsposePdfGraphicsOptions`）、`AsposePdfGraphicsDetection`、`AsposePdfParser.GraphicsDetectionMetadataKey`／`VisionCandidatesMetadataKey`。
- 要讓含圖的 PDF 頁也送 Vision，設定 `PdfGraphics.Mode`（見「PDF 圖文混合頁的 Vision 候選」）。開啟後送 Vision 的頁數會增加，請留意 Vision 服務的用量。

## 0.2.0 → 0.2.1 升級

只有新增成員與一個可為 `null` 的欄位，既有程式碼不需修改，資料庫也不需要 migration（章節資料表沒有變動）。

- 新增：`ChunkSourceMetadata.SectionIndex`、`LectioVectorRecord.SectionIndex`、`IDocumentStore.ListSectionsAsync`、`IDocumentStore.GetSectionByIndexAsync`、`StoredSectionSummary`。
- 舊資料的 `SectionIndex` 為 `null`；需要時重新入庫，Milvus 另需使用新的 collection（見「章節存取」）。
- MCP 輸出的 `source` 物件多了 `sectionIndex` 欄位。

## 0.1 → 0.2 遷移

所有套件版本升為 `0.2.0`。新增成員皆有預設實作，既有呼叫端與自訂實作多半可直接重新編譯；下列為會改變行為的項目。

| 項目 | 0.1 | 0.2 | 遷移方式 |
| :--- | :--- | :--- | :--- |
| 找不到解析器／無副檔名 | `NotSupportedException` | `LectioException`，`unsupported_format` | 改攔截 `LectioException` 並依 `Code` 判斷 |
| 超過 `MaxFileSizeBytes` | `InvalidOperationException` | `file_too_large` | 同上 |
| 密碼錯誤或需要密碼（Aspose 軌） | `InvalidOperationException` | `password_protected` | 同上 |
| 加密的 `.docx`／`.xlsx`／`.pptx`（開源軌） | `NotSupportedException` 或資料毀損類例外 | 一律 `password_protected`；**開源軌不支援解密**，提供密碼也一樣 | 需要解密請改用 Aspose 軌，或由呼叫端先解密 |
| 毀損或格式不符的檔案 | `InvalidOperationException` 或第三方例外 | `corrupted_file` | 同上 |
| 解析器／切片器內未分類的例外 | 原例外直接外拋 | 解析器內的例外（含 `ArgumentException`、`NotSupportedException`、`EndOfStreamException`）為 `parse_failed`；切片器拋出的 `ArgumentException` 原樣外拋 | 依 `Code` 處理；呼叫端自己的參數錯誤（不可讀的串流、`MaxFileSizeBytes <= 0`）仍為 `ArgumentException` |
| 空文件（切片結果為 0） | 成功入庫 0 個 chunk，並刪除舊向量 | 拋 `empty_content`，且不刪除舊資料 | 需要容許空文件時攔截該 `Code` |
| 視覺辨識全部失敗 | 一律降為警告 | 僅在「視覺呼叫全部失敗，且文件沒有其他可用文字」時拋 `vision_unavailable`；其餘情況仍降為警告 | 依需求攔截；`OpenAiCompatibleVisionExtractor` 自身例外型別不變 |
| Embedding／向量庫／文件庫失敗 | 原例外直接外拋 | 包裝為對應的 `LectioException`，原例外在 `InnerException`；向量數不符由 `InvalidOperationException` 改為 `embedding_failed`。`ArgumentException` 系列與 `NotSupportedException` 不包裝 | 改以 `Code`／`IsTransient` 判斷 |
| `AdditionalProperties` | `EmbeddingGenerationOptions.AdditionalProperties` 被忽略 | 併入請求本文最上層；保留欄位衝突拋 `ArgumentException` | 若曾有程式傳入且不希望送出，移除該屬性 |
| 錯誤訊息 | 含檔名與支援的副檔名清單 | 不含檔名、文件內容與副檔名清單 | 需要檔名時由呼叫端自行附加 |
| 檢索過濾 | 空清單或無法解析的數值過濾會把常數 `false` 送進向量庫 | 直接回傳空結果，不查詢向量庫 | 無需處理 |
| `IDocumentStore.ListDocumentsAsync`／`DeleteKnowledgeBaseAsync`、`IIngestionPipeline.DeleteKnowledgeBaseAsync` | 無此成員 | 新成員有預設實作，但**會拋 `NotSupportedException`** | 自訂實作需補上這些成員才能刪除知識庫；內建 InMemory 與 EF 實作已支援 |
| `IIngestionPipeline.IngestAsync` 進度多載、`ILectioPipeline.ProcessAsync` 進度多載 | 無 | 預設實作忽略 `progress` | 自訂實作需自行轉發才有進度 |
