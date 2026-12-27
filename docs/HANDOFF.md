# fast-common 交接

**接力棒：** 進行中。Claude（2026-12-27 19:50），在 `claude/project-thread-utpylr`，合併目標是 `claude/project-thread-j934em`，範圍是整個儲存庫。

接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。以前的紀錄、驗收連結與踩過的坑在 [history.md](history.md)，需要時才讀。

## 現況

- 功能都在工作分支上：`protocol`、`look`、`data`、`sandbox`、`read`、`ocr`、`probe`、`ui`、`log`、`public-check`。`page` 是試作。
- 審查：Fable 已看過全部程式碼，並逐項複查修正。Gemini 還沒審全部程式碼，只審過 `log/`、FastPdf 使用的 C# 協定與 FastOcr 的建置。
- 送外部審查的提交編號寫在 [PR #1](https://github.com/cct08311github/fast-common/pull/1) 的說明。
- 只有一個檔案要由使用者自己確認：`ocr/tests/page.gray.gz`，自造的測試圖片，SHA-256 `250b4d20a2399e04bccb884380216651b27b4af08dc6f86b8057403da25ff1cf`。

## 下一步

1. 處理外部審查的意見：逐項查證、修正、補測試，複查後重新定出提交。
2. 使用者確認上面那個檔案後，請各工具把固定的提交換成審過的那一個。
3. 其他七個儲存庫的 `.githooks/pre-push` 換成新的提交編號與 SHA-256，並把 `set -- pre-push` 改成 `set -- pre-push "$2"`。fast-pdf 換上後，三個加密的測試 PDF 可能要列入 `.public-check-allow` 的 `author`。
4. 等使用者在目標電腦執行 FastProbe 的結果，再和 FastPdf 商定 `page/DESIGN.md`。
5. 審查與檢查都通過後，請使用者同意用 merge commit 合併 PR #1 到 `main`。工具固定用某個提交，不可 squash 或 rebase。
6. 選做：FastRead 每秒讀約 46 MB 的活頁簿內容，還可以加快。

## 工具換提交時會碰到的改變

- 用 C# `PipeServer` 的工具必須換到 `cc4c323` 或之後，舊版的管道可能在呼叫端提早離開後不再回應。
- `CommandAction` 多一個 `InputFocus`：把焦點交給輸入框。沒有萬用分支的 `match` 要補上。
- `Answer.Read` 讀到的訊息可直接顯示。其他工具傳來的名稱先經過 `Answer.Shown`（Rust 為 `shown`）。
- 用 `--request` 或 `--capabilities` 啟動的程式，目前資料夾是它自己的資料夾。
- `read` 的兩個答案讀取函式多一個參數「用途」，超過上限的答案一律拒絕。
- 讀取程式的 `licenses` 資料夾要一起散布。

## 已定案，不重議

| 決定 | 原因 |
|---|---|
| 溝通格式只以 `protocol/SPEC.md` 為準，各工具不另寫一份 | 避免規格分岔 |
| 工具各自鎖定提交、各帶一份讀取程式，只啟動自己資料夾裡的那一份 | 更新互不影響，也不會啟動被換掉的程式 |
| 項目之間不互相引用；不收任何工具的畫面流程、設定與資料格式 | 不疊床架屋 |
| 不接受外部的修改 | 每一行都要審過才使用 |

## 未解決與待確認

- 使用者還沒執行 FastProbe。結果回來前，隔離讀取程式不接到任何工具。
- 真實的注音選字還沒在 `ui` 測過；`public-check` 的 hook 還沒在 Windows 執行過。
- Rust 畫面元件若超過約 8,000 行，或需要支援螢幕報讀，要重新評估是否改用 C# 畫面。
