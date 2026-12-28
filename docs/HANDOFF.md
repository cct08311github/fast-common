# fast-common 交接

**接力棒：** 進行中，Claude，2026-12-28 22:42，分支 `claude/project-thread-b0sqt4`（從 `claude/project-thread-utpylr` 開出）。正在做「下一步」第 1 項：修第七輪（`0be3fd7`）的待修清單，修完並檢查全過後送第八輪。

**主線這一版尚未完成全版審查（2026-12-28）：** 使用者決定這一次先合併到 `main`、之後補審，不是審查通過。**不可從這一版發佈**；發佈前要用 `ai-review` 補審全部程式碼（含安全），並修正屬實的意見。本檔其他地方寫的合併順序與收據條件，這一次不適用，之後的合併照舊。審查意見的修正在 `claude/project-thread-b0sqt4` 繼續；下面提到的其他舊分支可能已刪除，內容都在 `main`。

- 在 `claude/project-thread-b0sqt4` 上接手，不要用草稿 [PR 14](https://github.com/cct08311github/fast-common/pull/14) 的分支。工具只能推自己的分支時，從它開新分支。
- 併回要合併兩次，都用 merge commit，不可 squash 或 rebase，審過的提交編號才留得住。每一次都要有自己的審查收據。收據綁定送審的提交，合併後會是另一個編號：合併完用 `git diff <審過的提交> <合併提交>` 確認內容完全相同，並把兩個提交編號都寫進 PR 說明；不同就要重審：

  | 次序 | 從 | 到 | 收據 |
  |---|---|---|---|
  | 1 | `claude/project-thread-b0sqt4`（含 PR 14 的全部提交；合併後 PR 14 會自動標為已合併） | `claude/project-thread-j934em` | 以 `j934em` 為目標，差異另送一次 |
  | 2 | `claude/project-thread-j934em`（PR 1） | `main` | 全版審查 |

- 審查收據綁定提交，所以先把接力棒改成「進行中」並推送，**那個提交就是要送審的提交**；送審期間不要再提交。

接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。以前的紀錄、驗收連結與踩過的坑在 [history.md](history.md)，需要時才讀。

## 現況

- 功能都在工作分支上：`protocol`、`look`、`data`、`sandbox`、`read`、`ocr`、`probe`、`ui`、`log`、`public-check`。`page` 是試作。
- 審查：做過哪幾輪、結果與改了什麼，見 [reviews/65332d9.md](reviews/65332d9.md)；每一段審的是哪個提交，只在審查工具的收據裡。ai-review 還沒審完全部程式碼，不可發佈。
- 檢查全部通過的提交編號寫在 PR 14 的說明；審完定案的提交寫在 [PR #1](https://github.com/cct08311github/fast-common/pull/1) 的說明。
- 只有一個檔案要由使用者自己確認：`ocr/tests/page.gray.gz`，自造的測試圖片，SHA-256 `250b4d20a2399e04bccb884380216651b27b4af08dc6f86b8057403da25ff1cf`。

## 下一步

1. 用 ai-review 送完整的審查，這是發佈與合併到 `main` 的條件。順序：
   - 送審前重讀審查技能的最新說明。直接以 `main` 為目標會被拒收，因為有一個審查工具不收的測試檔（`ocr/tests/page.gray.gz`）；要由固定這個提交的上層儲存庫，用子模組快照送，上層自己的差異那一段不送。段數與段號由審查工具依當時的檔案算出，每次重算（第五到七輪都是 45 段）。不同段可以同時送，第七輪後段用 3 段並行。
   - 前幾輪已查證、決定不改的事項列在 [reviews/65332d9.md](reviews/65332d9.md)「決定不改的事項」，再出現時直接對照。
   - 一輪的意見全部查證、一次修完，Linux 與 Windows 檢查都過，才送下一輪；不為單一小修重送。
   - **恢復後先做**：待修清單（64 項）由使用者保管，不在儲存庫裡；接手的對話向使用者要。一次修完、Linux 與 Windows 檢查全過，再送第八輪。清單裡建議不修的 1 項要使用者明確接受。
   - 能不能確認收據，以當時的審查技能條文為準。2026-12-28 晚上的版本要求：和安全有關的，低風險也要修完；其餘低風險要使用者明確接受。「決定不改的事項」裡和安全有關的 15 項，確認收據前也要請使用者看過。
   - 每送一輪都要使用者針對那一輪同意。
   - 全版的收據不能用來做上表的第 1 次合併。全版通過、提交不再變動後，那段差異另送一次，通過才合併。
   - 全部段落審完後，才請使用者確認上面那個測試檔，要列出完整的 SHA-256 與審查工具算出的清單摘要。
   - 定案後把提交編號寫進 PR #1 的說明。使用者 2026-12-28 的決定：任務完成後主動合併到 `main`，並刪掉已完整併入的分支；其他工具固定的提交要先確認在 `main` 或保留的分支上找得到。
2. 使用者確認上面那個檔案後，請各工具把固定的提交換成審過的那一個。
3. 先在 Windows 實際推送一次測試 hook（正常內容放行、假金鑰擋下），再更新其他七個儲存庫的 `.githooks/pre-push`。它們沒有自己的 `check.py`，由 hook 下載固定提交的那一份並核對 SHA-256，所以**不可整份換成這裡的**：下載與核對的部分要留著。要換的有四處：提交編號（連同註解裡的連結）用第 1 步審完後定出的那一個；SHA-256 是那個提交裡 `public-check/check.py` 的；參數檢查（`case $# in` 那一段，會把遠端位址交給 `check.py`）與試用 Python 的方式照這裡的寫法，並用試出來的那個 Python 核對與執行。換完在該儲存庫試三種情況：正常內容放行、假金鑰擋下、SHA-256 不符時停下。fast-pdf 換上後，三個加密的測試 PDF 可能要列入 `.public-check-allow` 的 `author`。同時把 AGENTS.md 的審查規則（「進行中」一條、長期規則第三條，共兩處）換成這裡的寫法：這裡先改了，其他七個還是舊的「Fable 與 Gemini 各自審查」。
4. 等使用者在目標電腦執行 FastProbe 的結果，再和 FastPdf 商定 `page/DESIGN.md`。
5. 審查與檢查都通過後，用 merge commit 合併 PR #1 到 `main`。工具固定用某個提交，不可 squash 或 rebase。
6. 選做：FastRead 每秒讀約 46 MB 的活頁簿內容，還可以加快。

## 工具換提交時會碰到的改變

- 用 C# `PipeServer` 的工具必須換到 `cc4c323` 或之後。
- `read` 的儲存格多一個「公式取自哪一格」（C# `TakenFrom`、Rust `taken_from`），備註多兩種 `Formula`、`UnknownForm`，有 `UnknownForm` 時不可說兩份文件相同。比較兩份活頁簿前先讀 [read/SPEC.md](../read/SPEC.md) 的「What may be called equal」。
- 檔案識別碼的來源與位元組順序現在寫明在 [protocol/SPEC.md](../protocol/SPEC.md) 第 5 節：`file_id` 依記憶體順序寫，不先轉成數字。
- 收件端現在拿到整個要求，含編號：Rust 的 `Receiver::take(Request, caller: u32)` 與 `Incoming::Mine(Request, Reply)`，C# 的 `IReceiver.Take(Request, int caller)` 與 `StandardRequest.Request`（原本是 `Action`）。`caller` 是呼叫端的程序編號，只用來和最上層的視窗比對，不能當成身分證明；用 `--request` 送來的沒有這個編號。答案的編號仍由函式庫填。用 `--request` 啟動時，輸入 5 秒沒有結束就以結束碼 2 結束，寫答案也最多等 5 秒；轉送 `status`、`search` 最多等 1 秒。新增代碼 9：要求可能已送到，但沒有等到答案；不可自動重送，也不可說成對方沒有收下。用 `StartWith`、`start_with` 啟動程式的呼叫端，會直接得到 `NoAnswer`，不必另外判斷代碼 9。
- Rust 的 `Action` 多了 `HideResults`、`QuickNote`；沒有萬用分支的 `match` 要補上。
- 答案的 `message` 超過 1,000 個字元會被切短；`result` 若含 `null`、小數、太深或太大的內容，就保留原來的代碼，不帶 `result` 與 `message`；期待 `result` 的呼叫端要當成沒有答案。`show_results` 的座標與大小限制在 1,000,000 以內。
- `log`：Rust 版要求以 `panic = "abort"` 建置。C# 版收到內含 `TimeoutException` 的取消例外時會照記。
- `sandbox`：輸出超過上限時沒有結束碼（C# `Outcome.Code` 為 null）；時限為負或過長、記憶體上限不是正數時擲出例外；容器名稱的頭尾要是字母或數字，不分大小寫，同一個使用者在所有工作階段合計只能有一個。新舊版本彼此不互斥，所以同一個容器名稱的工具要一起換。
- `sandbox` 的 C# `ContainerKind` 改成 0＝`Strict`、1＝`Ordinary`，原生匯出函式改名為 `fast_sandbox_start_2`，所以 C# 與原生 DLL 要取自同一個提交、一起換，混用會直接失敗。另一個程式正在改同一個資料夾的權限時回錯誤 170，稍後再試；網路資料夾一律拒絕。`Talk` 與 `Exchange<T>` 到期時回 null，不再交出過期的答案。
- `log`：C# 版同一次執行超過 64 種錯誤後，其餘的共用一個計數，紀錄裡不寫次數。
- `public-check`：`private-terms.txt` 也會從主工作樹旁與上層專案旁尋找；字詞與數字相接、寫成跳脫字元時也找得到，換版後可能出現新的發現。
- `read` 解析變嚴：儲存格樣式、數字格式編號、列號、欄範圍不是有效數字時拒絕；單一清單超過 100 萬項時拒絕；工作表與文件種類不合的答案一律不收。少數位元組損壞的 UTF-8 仍以 UTF-8 讀，並標為猜測。工具與讀取程式要取自同一個提交。
- `read` 的兩個答案讀取函式會檢查順序：工作表的列只能在工作表段落裡而且列號遞增，`formats` 只能在第一張工作表之前。百分比只有 `0%`、`0.00%` 這類格式會顯示，其他格式的顯示文字是空的。
- `ui` 的清單：資料換掉選取的項目、呼叫端用 `select` 換了選取、或空清單剛出現之後，要畫過一次、或使用者自己選過，Enter 才有作用（空清單的按鈕含空白鍵）；早按的不會補做。停用按鈕或欄位改用 `set_disabled`。視窗換大小後先呼叫 `Toast::place` 再看 `wake`。
- 下次從 FastFiles 複製 `folding.txt` 時，檔頭的授權路徑要改成這裡的 `licenses/`，並保留這裡檔頭對雜湊算法（`#` 前的空白不算）的說明。
- C# 專案現在預設以鎖定模式還原，鎖定檔含 `win-x64` 與 `linux-x64`，`publish -r` 只能用這兩個；要單獨還原時用 `-p:RuntimeIdentifier=`，不要用 `restore -r`。更新套件時要加 `-p:RestoreLockedMode=false`。使用這些 C# 專案的工具，`global.json` 也要固定在相同的 SDK（10.0.116），並和本儲存庫一起換版，否則鎖定還原會失敗；不要因此關掉鎖定。
- `CommandAction` 多一個 `InputFocus`：把焦點交給輸入框。沒有萬用分支的 `match` 要補上。
- `Answer.Read` 讀到的訊息可直接顯示。其他工具傳來的名稱先經過 `Answer.Shown`（Rust 為 `shown`）。
- 用 `--request` 或 `--capabilities` 啟動的程式，目前資料夾是它自己的資料夾。
- `read` 的兩個答案讀取函式多一個參數「用途」，超過上限的答案一律拒絕。
- 讀取程式的 `licenses` 資料夾要一起散布。
- 第三輪之後：
  - `sandbox`：`own_folder`（C# 同）只收正規化後的本機路徑，尾端是句點、空格或名稱含冒號的一律拒絕。
  - `protocol`：`capture` 存進收件匣才可回代碼 0，存不成回 7。用 `--request` 啟動的程式收到 `lock`，但另有同檔名的程序在執行（例如以系統管理員身分開啟的那一份）時回 7，呼叫端不可說成已鎖定。`moved` 的比對步驟寫在 [protocol/SPEC.md](../protocol/SPEC.md) 第 5 節。C# 啟動的程式不再繼承呼叫端的標準錯誤輸出。
  - `read`：不認得的儲存格類型，以及含空白或 `=` 的定義名稱都拒絕；ZIP64 結尾紀錄的長度與位置要標準。`altChunk`、`subDoc` 有 `UnknownForm` 備註。`Name` 備註會寫 `localSheetId=` 與 `hidden=1`。工作表上的文字方塊與列印頁首頁尾不讀，也沒有備註，不可說這些相同。
  - `page`：`PageTalk` 的 `Open`、`Draw` 擲出例外後不可再用，要結束讀取程式。
  - `ocr`：判斷為日文的頁面（至少兩種不含「の」的假名，且每 20 個漢字至少一個）不轉換字形。日文與直排中文不在支援範圍，欄數改變時順序可能不對。
  - `ui`：`measure_sensitive` 沒有覆寫時只估算，不走一般量測。按住 Enter 或空白鍵會重複送出，呼叫端要自己略過會按下按鈕的重複按鍵。
  - `public-check`：檔名、分支名與 Office 檔內部名稱會用多種編碼查找，換版後可能出現新的發現。
- 第四輪之後：
  - `protocol`：以系統管理員身分執行的程式不能詢問其他程式支援哪些動作（`CapabilitiesOf`、`capabilities_of` 回 null、None）。`capture` 與 `lock` 都是做完才回代碼 0。
  - `sandbox`：`Talk` 的 callback 在期限內丟出的例外都會傳出來，包括它自己的 `TimeoutException` 與讀到結尾後的 `IOException`；到期後丟的則得到 null。
  - `read`：Word 表格裡不在儲存格內的段落或表格拒絕；定義名稱只拒絕 XML 空白與 `=`。
  - `ui`：滑鼠按下只作用在上次畫出的項目，資料換了或捲動後要先重畫。自己實作 `Measure` 而且清單有命中標記時，要覆寫 `measure_text`。
  - `log`：`running` 開不起來時不輪替 `errors.log`。
- 第五輪之後：
  - `sandbox`：取消後最多約 2 秒返回，不再等完整時限。資料夾上直接設了拒絕所有容器時，啟動失敗（`Folder` 步驟，代碼 5），以前會回報成功。資料夾正被別的程式以刪除權限開著時回代碼 32。
  - `log`：`Start`、`start` 只有第一次成功算數，之後回 false，不開檔案。
  - `read`：Word 與投影片表格裡，位置不對的列、儲存格與段落都拒絕。純文字的一行超過單一文字上限後，那一行其餘不再讀。
  - `ui`：滑鼠放開、`reset` 之後與按鈕移動之後，也只作用在上次畫出的項目。輸入法一直沒回應時，`cancel` 回 `GivenUp`。`measure_text` 對單行文字量完整寬度。
  - `public-check`：Office 檔裡內嵌檔案的名稱也套用 `file-name` 規則，例外寫法是 `file-name <Office 檔> <內嵌名稱>`；以少見壓縮法存的 Office 檔回報 `unreadable`。換版後可能出現新的發現。
- 第六輪之後：
  - `sandbox`：最嚴格隔離帶資料夾的啟動（文字辨識）只能放在能設權限的磁碟（NTFS、ReFS）；FAT32、exFAT 在 `Folder` 步驟回代碼 50，工具要請使用者改放到 NTFS 磁碟，不可退回一般隔離：它在這種磁碟讀得到沒有授權的檔案。不帶資料夾的啟動不受影響。資料夾授權後，更新檔案要用複製或整個資料夾替換；從別處搬進來的單一檔案可能讀不到。
  - `read`：隱藏文字裡的文字方塊，內容也標成隱藏。
  - `public-check`：換版後可能出現新的發現。
- 三支 `pack.ps1` 開始時會刪掉 `$Output` 下自己的成品資料夾，先用 `.part` 結尾的名稱建置，全部檢查通過才改成正式名稱，所以失敗或中斷都不會留下像成品的東西。它們會先檢查環境：Rust 版本與 `rust-toolchain.toml` 不同、上層資料夾或 Cargo home 有另一份 Cargo 設定檔、或設了會改變建置的環境變數時停下。放在有 `.cargo/config.toml` 的儲存庫裡當子模組時，要另外取出一份再打包。

## 已定案，不重議

| 決定 | 原因 |
|---|---|
| 溝通格式只以 `protocol/SPEC.md` 為準，各工具不另寫一份 | 避免規格分岔 |
| 工具各自鎖定提交、各帶一份讀取程式，只啟動自己資料夾裡的那一份 | 更新互不影響，也不會啟動被換掉的程式 |
| 項目之間不互相引用；不收任何工具的畫面流程、設定與資料格式 | 不疊床架屋 |
| 不接受外部的修改 | 每一行都要審過才使用 |
| 發佈前以 ai-review 審完全部程式碼並通過為準，不限定模型 | 使用者的決定；寫程式的那個對話自己檢查仍不算 |
| 讀取程式啟動失敗時，不延長逾時、不放寬隔離、不修改已簽署的檔案 | 一般隔離仍讀得到使用者的登錄設定，只當備案 |

## 未解決與待確認

- FastFiles 接協定時，識別碼要依上面的位元組順序；它畫面上顯示的檔案編號是另一種順序，不可直接拿來用（請 Codex 處理）。
- `data/version-names.json` 的新版要由 FastFiles 補齊 [data/README.md](../data/README.md)「Not settled yet」列的規則與案例（請 Codex 處理）。
- 測試 `BadCallersHarmNobodyElse` 以前偶爾逾時，原因沒有證實；再發生時要查，不可只重跑。
- 使用者還沒執行 FastProbe。結果回來前，隔離讀取程式不接到任何工具。
- 真實的注音選字還沒在 `ui` 測過；`public-check` 的 hook 還沒在 Windows 執行過。
- Rust 畫面元件若超過約 8,000 行，或需要支援螢幕報讀，要重新評估是否改用 C# 畫面。
