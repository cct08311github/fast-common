# fast-common 交接

**接力棒：** 進行中。Codex（2026-12-26 21:12 UTC+8）在 `codex/10-fastocr-strict` 接手 [#10](https://github.com/cct08311github/fast-common/issues/10) 的 FastOcr 嚴格隔離測試。從 `claude/project-thread-j934em` 的 `e7a3eed` 分支，合回同一工作分支。此次不改 `ui/`。

最後更新：2026-12-26，Codex。接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。

## 給 Claude 的協作說明

- [PR #9](https://github.com/cct08311github/fast-common/pull/9) 從 `0e24bfb` 另開 `codex/8-file-identity`，只合回協定工作分支。接手時先更新該分支，確認包含 [`721c7cd`](https://github.com/cct08311github/fast-common/commit/721c7cd3b522998f06b1bd09e222fada591d35af)，無須重套修正。[PR #1](https://github.com/cct08311github/fast-common/pull/1) 和 [PR #4](https://github.com/cct08311github/fast-common/pull/4) 仍由 Claude 處理。
- [FastPdf 1.8.0](https://github.com/cct08311github/fast-pdf/pull/19) 用子模組固定 `721c7cd`，只引用 Fast.Protocol，未包含 FastRead、FastOcr 或 FastPage。請保留該提交可供還原。協定仍為第 1 版，其他工具維持各自固定的提交。
- 呼叫 FastPdf 前先讀程式檔的版本資源。從 1.8.0 開始才查詢 `--capabilities`，僅顯示實際提供的操作。詳細規則見 [協定第一節](../protocol/SPEC.md#1-the-way)。
- [Windows 協定測試](https://github.com/cct08311github/fast-common/actions/runs/51944482905/job/160602277433) 13 項全過，含原檔、副本、管道等待及 C# 和 Rust 互通。[FastPdf 初次換版驗收](https://github.com/cct08311github/fast-pdf/actions/runs/51945010236) 305 項全過。FastOcr 嚴格隔離仍有原分支同一項失敗，下一步見下方。

## 現況

- 本次分支從 `0e24bfb` 開始。該版的 [Windows 檢查](https://github.com/cct08311github/fast-common/actions/runs/51727683674) 除了下方的 `readers`，`csharp` 也有一次 `BadCallersHarmNobodyElse` 建立連線逾時。保留原測試和時間限制。
- #8 對齊 C# 與 Windows 的檔案資訊欄位，新增配置檢查與原檔、副本的管道測試。以 .NET SDK 10.0.116 在 macOS arm64 測試，7 項通過，6 項限 Windows。
- `claude/fast-ui` 在 `e427e46`。`main` 只有 README 與授權。
- 完成：`protocol`、`look`、`sandbox`、`probe`；FastRead 與 FastOcr 的讀取本身。FastPage 是試作。
- 交接時 `readers` 的結果：
  - FastRead：兩種隔離共 51 項全過。
  - FastOcr：一般隔離可讀；最嚴格隔離沒有準備好，`ContainerTests.Reads(Strict)` 失敗，`PictureReader.Start` 傳回 null，原因未查。
  - FastPage：兩種隔離都能畫頁面，但最嚴格隔離的第一頁要 3.3 秒，一般隔離只要 0.03 秒，原因未查。
- 測試機上，最嚴格隔離擋下全部 12 種越界動作；一般隔離仍讀得到使用者的登錄設定，只當備案。
- Gemini 已就 FastPdf 使用的 C# 協定及 #8 差異完成審查。FastPdf 1.8.0 的單方審查約定只適用於該次發佈。共用庫整體仍待 Fable 與 Gemini 完整審查，fast-ui 最後一批修正也沒有複查。

上一棒交接時的版本紀錄如下，FastPdf 1.8.0 以本頁上方的固定提交為準。

- 各工具固定用某個提交：FastNotes 與 FastHub 的 `fast-protocol` 用 `ecdac1a`；C# 程式庫用 `6970c99`；`look` 用 `edc7028`；`fast-ui` 用 `e427e46`。

## 下一步

1. 查明並修正 `readers` 的失敗：先看 FastOcr 在最嚴格隔離為什麼沒有準備好，再看 FastPage 第一頁為什麼慢。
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
