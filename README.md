# Lectio

跨平台 `.NET 10` 通用 RAG 檔案分析、視覺理解轉接與結構感知切片元件庫（純元件庫 / NuGet SDK）。

## 設計目標

- **統一檔案解析契約**：將 Word、Excel、PowerPoint、PDF、圖片與純文字統一轉為乾淨的結構化中間模型（Markdown + HTML 複雜表格 + 來源溯源 Metadata）。
- **雙解析引擎架構**：
  - **企業滿血版（`Lectio.Parsers.Aspose`）**：支援 Aspose.Total（舊版二進位格式、Excel 公式重算、Chart 與投影片整頁轉圖），授權檔透過環境變數/路徑於執行期掛載。
  - **開源降階版（`Lectio.Parsers.OpenSource`）**：完全採用 MIT / Apache-2.0 / BSD 安全授權套件，零付費授權即可獨立運作。
- **GPU 視覺理解轉接（`Lectio.Vision`）**：透過標準 OpenAI-Compatible API 銜接內部 `vLLM` / `SGLang` 視覺模型，內建併發限流保護線上推論資源。
- **格式感知智慧切片（`Lectio.Chunking`）**：支援章節階層繼承、Excel 強制表頭注入、合併儲存格 HTML `<table>` 保護與 PowerPoint 單頁語意切片。

## 目錄結構

```text
Lectio/
├── docs/plans/            # 主計畫 (master-plan.md) 與細部計畫 (subplans.md)
├── src/                   # 核心元件庫專案（可打包成 NuGet）
├── tools/                 # 本機開發驗收用 CLI（Lectio.Cli）
├── tests/                 # 單元測試、整合測試與脫敏黃金測試集 (fixtures/)
├── deploy/                # 跨平台 Linux Docker 與 CJK 字型部署範本
├── AGENTS.md              # AI / Sub-agent 開發規範與防幻覺查證守則
├── Directory.Build.props  # 全專案共用 .NET 10 建置設定
└── Directory.Packages.props # 中央套件版本管理
```

## 開發計畫與規範

- 總控計畫：[docs/plans/master-plan.md](./docs/plans/master-plan.md)
- 細部計畫（SP-01 ～ SP-10）：[docs/plans/subplans.md](./docs/plans/subplans.md)
- AI 開發與防幻覺規範：[AGENTS.md](./AGENTS.md)
