# fast-common 交接

**接力棒：** 可接手。Codex（2026-12-27 00:05 UTC+8）處理 [#10](https://github.com/cct08311github/fast-common/issues/10) 的 FastOcr 嚴格隔離啟動。合併前看 [PR #11](https://github.com/cct08311github/fast-common/pull/11) 的 `codex/10-fastocr-strict`，合併後請在 `claude/project-thread-j934em` 更新。此次沒有改 `ui/`。

最後更新於 2026-12-27，Codex。接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。

## 錯誤日誌（2026-12-27，Claude，分支 `claude/project-thread-pj7jzu`）

- 新增 `log/`：Rust 的 `fast-log` 與 C# 的 `Fast.Log`，規格只看 [`log/SPEC.md`](../log/SPEC.md)。不影響其他項目，也沒有改工作分支上的程式。
- 工具固定用某個提交，請用 merge commit 合併，不要 squash，否則那個提交可能取不到。
- 還沒有 Fable 與 Gemini 的審查。

## 給 Claude 的協作說明

- [PR #11](https://github.com/cct08311github/fast-common/pull/11) 從 `e7a3eed` 分出，只合回協定分支。請先更新該分支，確認 `ocr/build-runtime.ps1`、`ocr/check-runtime.ps1` 和兩種隔離的 `ReadyThenEof` 都在，再處理畫面分支。共用庫未發版，請勿因此改動各工具固定的提交。
- [PR #9](https://github.com/cct08311github/fast-common/pull/9) 從 `0e24bfb` 另開 `codex/8-file-identity`，只合回協定工作分支。接手時先更新該分支，確認包含 [`721c7cd`](https://github.com/cct08311github/fast-common/commit/721c7cd3b522998f06b1bd09e222fada591d35af)，無須重套修正。[PR #1](https://github.com/cct08311github/fast-common/pull/1) 和 [PR #4](https://github.com/cct08311github/fast-common/pull/4) 仍由 Claude 處理。
- [FastPdf 1.8.0](https://github.com/cct08311github/fast-pdf/pull/19) 用子模組固定 `721c7cd`，只引用 Fast.Protocol，未包含 FastRead、FastOcr 或 FastPage。請保留該提交可供還原。協定仍為第 1 版，其他工具維持各自固定的提交。
- 呼叫 FastPdf 前先讀程式檔的版本資源。從 1.8.0 開始才查詢 `--capabilities`，僅顯示實際提供的操作。詳細規則見 [協定第一節](../protocol/SPEC.md#1-the-way)。
- [Windows 協定測試](https://github.com/cct08311github/fast-common/actions/runs/51944482905/job/160602277433) 13 項全過，含原檔、副本、管道等待及 C# 和 Rust 互通。[FastPdf 初次換版驗收](https://github.com/cct08311github/fast-pdf/actions/runs/51945010236) 305 項全過。FastOcr 的後續驗收見下方。

## 推送前的公開內容檢查

- [`public-check/`](../public-check/README.md) 在推送前檢查金鑰、信箱、內網位址、私人路徑與私人字詞，八個儲存庫共用。由 Claude 在 `claude/project-thread-14il1j` 加入，尚未經 Fable 與 Gemini 審查。
- 每份複製下來的儲存庫要執行一次 `git config core.hooksPath .githooks`。

## FastOcr 的 Windows 驗收

- [原先失敗](https://github.com/cct08311github/fast-common/actions/runs/51949711416/job/160618656217) 發生在第一次讀圖之前。[定位記錄](https://github.com/cct08311github/fast-common/actions/runs/51957192170/job/160642080659) 顯示嚴格隔離下，Windows 無法為原套件的 ONNX Runtime DLL 建立啟動環境（activation context）。檔案與匯入的程式庫均可讀。請勿延長逾時、放寬隔離或修改已簽署的檔案。
- 使用與 C# 套件相同版本的 Microsoft ONNX Runtime 1.32.0 原始碼，在連結時省略不需要的 DLL 資訊清單，保留 x64、ASLR、NX、CFG。依 [OCR 建置說明](../ocr/SPEC.md#2-building-the-windows-reader) 在 Windows x64 用乾淨的私人工作目錄執行 `./ocr/pack.ps1`。第一次建置需要 C++ 工具和網路，請預留時間。
- [Windows 測試](https://github.com/cct08311github/fast-common/actions/runs/51966853555/job/160689336507)（`15b94b0`）FastRead 51、FastOcr 13、FastPage 3、協定 13 項全過。兩種隔離都只回 9 位元組就緒訊息並在空輸入結束時正常退出，連讀兩次、逾時終止與後續拒讀通過。嚴格隔離 309 毫秒就緒，兩次讀圖 2191、1781 毫秒。這是一台測試機的結果。
- [建置工作](https://github.com/cct08311github/fast-common/actions/runs/51966853555/job/160672502131) 會把檔案交給同一次執行中的讀取測試，保留一天。已核對壓縮檔摘要、原生 DLL、LICENSE、NOTICES 和 README。跨工作傳遞不依賴快取。封裝也會核對檔案雜湊和相依的程式庫。最終分支和合回後的驗收紀錄見 [#10](https://github.com/cct08311github/fast-common/issues/10) 及 [PR #11](https://github.com/cct08311github/fast-common/pull/11)。
- macOS arm64 的 FastOcr 9 項模型測試通過，4 項需 Windows。Gemini 分三輪審查定位與修正至 `15b94b0`。此範圍不涵蓋共用庫整體發版。

## 現況

- #8 的工作分支從 `0e24bfb` 開始。該版的 [Windows 檢查](https://github.com/cct08311github/fast-common/actions/runs/51727683674) 除了當時的 `readers`，`csharp` 也有一次 `BadCallersHarmNobodyElse` 建立連線逾時。處理 #10 期間也曾發生一次，相同提交重跑通過。原測試和時間限制都保留。
- #8 對齊 C# 與 Windows 的檔案資訊欄位，新增配置檢查與原檔、副本的管道測試。以 .NET SDK 10.0.116 在 macOS arm64 測試，7 項通過，6 項限 Windows。
- `claude/fast-ui` 在 `e427e46`。`main` 只有 README 與授權。
- 完成：`protocol`、`look`、`sandbox`、`probe`；FastRead 與 FastOcr 的讀取本身。FastPage 是試作。
- 最新驗收中三個讀取程式在兩種隔離都可使用。
  - FastRead 保留原本的 51 項驗收。
  - FastOcr 的原因與驗收見上方。
  - FastPage 第一頁在嚴格隔離需 1503.8 毫秒，一般隔離為 32.2 毫秒。速度仍待查。
- 測試機上，最嚴格隔離擋下全部 12 種越界動作；一般隔離仍讀得到使用者的登錄設定，只當備案。
- Gemini 已就 FastPdf 使用的 C# 協定、#8 和 #10 修正進行審查。共用庫正式發版仍待 Fable 與 Gemini 各自完成全部程式碼及安全審查，fast-ui 最後一批修正也待複查。

上一棒交接時的版本紀錄如下，FastPdf 1.8.0 以本頁上方的固定提交為準。

- 各工具固定用某個提交：FastNotes 與 FastHub 的 `fast-protocol` 用 `ecdac1a`；C# 程式庫用 `6970c99`；`look` 用 `edc7028`；`fast-ui` 用 `e427e46`。

## 下一步

1. #10 的結果以 [PR #11](https://github.com/cct08311github/fast-common/pull/11) 及合回後 [PR #1](https://github.com/cct08311github/fast-common/pull/1) 的檢查為準。接著由 Claude 處理 #4、#1 的整合。FastPage 在嚴格隔離下顯示第一頁較慢，待另行排查。
2. 等使用者在目標電腦執行 FastProbe 的結果，特別是能否啟動與啟動毫秒數，再決定 FastPage 的做法，並和 FastPdf 商定 `page/DESIGN.md`。
3. FastRead 讀大型活頁簿改成邊讀邊傳，並量記憶體。
4. FastPage 的字型與中途停止。
5. Fable 完整審查（protocol、look、sandbox、讀取程式、fast-ui 一起），再送 Gemini。之後才合併到 `main`，並請各工具更新固定的提交。

## 已定案，不重議

| 決定 | 原因 |
|---|---|
| 溝通格式只以 `protocol/SPEC.md` 為準，各工具不另寫一份 | 避免規格分岔 |
| 工具各自鎖定提交、各帶一份讀取程式，只啟動自己資料夾裡的那一份 | 更新互不影響，也不會啟動被換掉的程式 |
| 項目之間不互相引用；不收任何工具的畫面流程、設定與資料格式 | 不疊床架屋 |
| 不接受外部的修改 | 每一行都要審過才使用 |

## 未解決與待確認

- 使用者還沒執行 FastProbe。結果回來前，隔離讀取程式不接到任何工具。
- 真實的注音選字還沒在 fast-ui 測過。
- Rust 畫面元件若超過約 8,000 行，或需要支援螢幕報讀，要重新評估筆記與啟動中心是否改用 C# 畫面。
