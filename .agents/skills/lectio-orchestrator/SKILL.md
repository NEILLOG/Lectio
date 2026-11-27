---
name: lectio-orchestrator
description: >-
  Orchestrates multi-tier sub-agent execution for the Lectio (.NET 10 RAG document
  parsing library) project. Use this skill when the user asks to execute, continue,
  dispatch, monitor, or resume Lectio development plans (SP-01 through SP-10) using
  the master plan and autonomous sub-agents.
---

# Lectio Sub-Agent 派工與進度中控（Orchestrator Runbook）

本 Skill 規範主模型如何扮演 **總控官（Orchestrator）**，依序與平行派發自治 Sub-agent 完成 `Lectio` 開發計畫，兼顧品質驗收與高階模型額度控制。

## 核心原則

1. **主模型只指揮與驗收，不親自寫大段實作碼**：主模型負責讀取進度、挑選合適模型層級、派發 Sub-agent、審核品質 Gate、更新進度表並向使用者彙報。
2. **Sub-agent 零提問、零中斷**：派出的 Sub-agent 全程不得向使用者發問或等待確認，遇未明細節依細部計畫的「預設決策邊界」自行拍板並寫進回報的 `Decisions`。
3. **防止平行檔案衝突**：當同時派發多個 Sub-agent（例如群組 C 或 D）時，**禁止 Sub-agent 修改共用的 `Lectio.slnx` 或 `Directory.Packages.props`**（改在回報中列出新增的 `.csproj` 與所需 NuGet 套件，由主模型於 Gate 階段統一收斂註冊，或先由主模型預先加入 `Directory.Packages.props`）。

---

## 標準派工流程

### Step 1：讀取進度與可派發群組
1. 讀取 [docs/plans/master-plan.md](../../../docs/plans/master-plan.md) 的進度總表與依賴 DAG，找出目前尚未勾選 `[ ]` 且前置依賴皆已 `[x]` 的細部計畫（`SP-XX`）。
2. 從 [docs/plans/subplans.md](../../../docs/plans/subplans.md) 只截取本輪要派發的 `SP-XX` 規格內容。

### Step 2：決定 Sub-Agent 模型層級（Model Routing）
使用 `invoke_subagent`（`TypeName: "self"`）派發，依任務難度指定 `Model` 參數：

| `Model` 參數 | 適用任務 | 對應角色 |
| :--- | :--- | :--- |
| `flash_lite` | 查本地 `~/.nuget/packages` 內 `.xml` 產出 API 速查表、產生脫敏測試夾具腳本、Warning/授權掃描 | 低階輕量（Haiku 級） |
| `flash` | 預設開發主力：`SP-01`、`SP-03`、`SP-04`、`SP-05`、`SP-06`、`SP-08`、`SP-09`、`SP-10` | 中階主力（Sonnet 級） |
| `pro` | 核心契約與高難度模組：`SP-02`（`Lectio.Abstractions`）、`SP-07`（`Lectio.Parsers.Aspose`），或由主模型觸發升級之複雜任務 | 高階攻堅（Opus 級） |

### Step 3：組裝自治派工 Prompt 並派發
1. 讀取並套用標準模板：[resources/subagent-prompt-template.md](./resources/subagent-prompt-template.md)。
2. 填入該 `SP-XX` 的任務規格、目標路徑、是否允許修改共用檔，以及嚴格回報格式。
3. 若本群組包含多個零相依的 `SP-XX`（如 `SP-03`/`SP-04`/`SP-05` 或 `SP-06`/`SP-07`），**在同一輪平行呼叫多個 `invoke_subagent`**（建議單批 2～3 個以控制併發）。
4. 派發完畢後結束當前 turn 被動等待系統喚醒，**切勿輪詢（No Polling）**。

### Step 4：品質 Gate 驗收與動態升級（Escalation）
收到 Sub-agent 回報後，主模型執行以下檢查：
1. **狀態與測試檢查**：確認 `STATUS == DONE`，且 `dotnet build` 與對應 `dotnet test` 皆為綠燈。
2. **紅線稽核**（對照 [AGENTS.md](../../../AGENTS.md)）：
   - 開源模組無 `EPPlus`（v5+）、`iText`、`Spire`、`IronPDF`、`Syncfusion`。
   - 無 `System.Drawing.Common` 相依。
   - 無任何 `*.lic` 檔寫入或進入 Git 追蹤範圍。
3. **動態升級規則（Escalation）**：
   - 若 `flash` / `flash_lite` 回報 `BLOCKED`，或在編譯/測試迴圈中修正 2 次仍失敗，或主模型判斷其產出的演算法/介面品質不足：
   - **立即升級改派 `pro` Sub-agent**（附上失敗診斷與前次產出），或由主模型介入調整介面契約後重派。
4. **群組收斂驗證**：若本批為平行派發，主模型統一將新建 `.csproj` 補登至 `Lectio.slnx`（與 `Directory.Packages.props`），並執行一次全 Solution 的 `dotnet build` 與 `dotnet test` 確認無整合衝突。

### Step 5：更新進度與向使用者彙報
1. 將通過 Gate 的項目於 [docs/plans/master-plan.md](../../../docs/plans/master-plan.md) 勾選為 `[x]`。
2. 每完成一個 Phase 或平行群組，向使用者輸出簡潔進度報告：
   - **本批完成項目**：`SP-XX` 狀態、測試通過數
   - **關鍵決策與升級記錄**：Sub-agent 自行拍板的 `Decisions`、是否有觸發 `flash → pro` 升級
   - **下一步動作**：即將派發的下一個群組清單（若已全部完成則彙整最終驗收成果）
