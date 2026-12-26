# fast-common 交接

**接力棒：** 進行中，Codex（2026-12-26 19:55 UTC+8）。本次只處理 [#8](https://github.com/cct08311github/fast-common/issues/8) 的 C# 檔案識別與驗證。分支 `codex/8-file-identity`，基於 `claude/project-thread-j934em` 的 `0e24bfb`。上一棒：Claude（2026-12-24 暫停）。`claude/fast-ui` 只接受修正。

最後更新：2026-12-26，Codex。接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。

## 現況

- 本次分支從 `0e24bfb` 開始。該版的 [Windows 檢查](https://github.com/cct08311github/fast-common/actions/runs/51727683674) 除了下方的 `readers`，`csharp` 也有一次 `BadCallersHarmNobodyElse` 建立連線逾時。保留原測試和時間限制。
- #8 對齊 C# 與 Windows 的檔案資訊欄位，新增配置檢查與原檔、副本的管道測試。協定格式不變。以 .NET SDK 10.0.116 在 macOS arm64 測試，7 項通過，6 項限 Windows。以本分支 PR 的 `csharp` 檢查核對 Windows 與跨語言結果。
- `claude/fast-ui` 在 `e427e46`。`main` 只有 README 與授權。
- 完成：`protocol`、`look`、`sandbox`、`probe`；FastRead 與 FastOcr 的讀取本身。FastPage 是試作。
- 交接時 `readers` 的結果：
  - FastRead：兩種隔離共 51 項全過。
  - FastOcr：一般隔離可讀；最嚴格隔離沒有準備好，`ContainerTests.Reads(Strict)` 失敗，`PictureReader.Start` 傳回 null，原因未查。
  - FastPage：兩種隔離都能畫頁面，但最嚴格隔離的第一頁要 3.3 秒，一般隔離只要 0.03 秒，原因未查。
- 測試機上，最嚴格隔離擋下全部 12 種越界動作；一般隔離仍讀得到使用者的登錄設定，只當備案。
- 審查：Fable 與 Gemini 都還沒審過這裡的程式。fast-ui 最後一批修正也沒有複查。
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
