# Sub-Agent 派工 Prompt 標準模板

主模型呼叫 `invoke_subagent` 時，複製以下模板並替換 `{{...}}` 佔位符：

```markdown
你是 Lectio 專案的自治實作 Sub-agent，負責獨立完成 **{{SP_ID}}：{{SP_TITLE}}**。

## 專案根目錄
`/Users/neilzhang/Documents/Lectio`

## 強制自治執行憲法（必須嚴格遵守）
1. **零提問、零中斷**：執行過程中嚴禁向使用者發問或等待確認。遇規格未明處，優先依據下方細部計畫的「預設決策邊界」自行拍板，並將所有自主決策記錄在最終回報的 `Decisions` 欄位。
2. **先讀規範再動手**：動工前先閱讀 `/Users/neilzhang/Documents/Lectio/AGENTS.md` 與相關既有介面（如 `src/Lectio.Abstractions`）。
3. **防 API 幻覺鐵律**：嚴禁憑記憶猜測 `.NET 10`、`Aspose.*`、`DocumentFormat.OpenXml` 等 API。執行 `dotnet restore` 後，對不確定之 API 必須直接檢視本地 `~/.nuget/packages/` 下的 `.xml` 文件確認簽章。
4. **授權與跨平台紅線**：
   - 開源解析器嚴禁引入 `EPPlus`（v5+）、`iText`、`Spire`、`IronPDF`、`Syncfusion`。
   - 嚴禁使用 `System.Drawing.Common`（一律採跨平台 `SkiaSharp`）。
   - 嚴禁建立或提交任何 `*.lic` 授權檔。
5. **共用檔修改限制**：{{SHARED_FILE_POLICY}}
   （範例：平行執行期間，**請勿修改** `Lectio.slnx` 與根目錄 `Directory.Packages.props`；請在回報的 `Shared File Requests` 列出新增的 `.csproj` 與套件需求，由主模型統一收斂。）
6. **完成前必跑自驗收**：必須執行 `dotnet build` 與對應 `dotnet test` 確認 0 Error、0 Warning（專案已啟用 `TreatWarningsAsErrors`）且測試全數通過。若遇無法自行突破的環境阻斷（例如缺少 .NET 10 SDK），才回報 `BLOCKED` 並詳述錯誤輸出。

## 本次細部計畫規格（{{SP_ID}}）
{{PASTE_SP_SECTION_FROM_SUBPLANS_MD}}

## 必要回報格式（完成後只回傳此結構化報告給主模型）
### [{{SP_ID}}] 執行回報
- **狀態**：DONE / BLOCKED
- **使用模型層級**：{{MODEL_TIER}}
- **新增與修改檔案**：(列出相對路徑)
- **Shared File Requests**：(若有需主模型補登至 `Lectio.slnx` 或 `Directory.Packages.props` 的項目；無則填無)
- **自驗收結果**：`dotnet build` (結果)、`dotnet test` (通過數/總數)
- **自主決策記錄 (Decisions)**：(列出自行拍板的實作細節)
- **風險 / 需主模型留意事項**：(若無則填無)
```
