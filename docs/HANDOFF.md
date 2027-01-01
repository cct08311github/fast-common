# fast-common 交接

**接力棒：** 可接手，2027-01-01。[#26 登記](https://github.com/cct08311github/fast-common/issues/26#issuecomment-8277460213) 的分支是 `codex/26-word-equations`。若尚未合併，請先看該票 PR。

**上一輪審完定案、給各工具用的提交是 `f60e38acaaefc259b5db16d2c0125065ba5cc706`**，已用 merge commit `46eab4b660a1811c7ee37d4db3d594a159648bac` 併入 `main`（[PR 16](https://github.com/cct08311github/fast-common/pull/16)），內容完全相同（`git diff` 核對過）。這個舊版未含 #18 至 #21 的修正。

接手與交棒的步驟見 [AGENTS.md](../AGENTS.md)。以前的紀錄、驗收連結與踩過的坑在 [history.md](history.md)，需要時才讀。

## 現況

- #26 修正 Word 段落外公式和下一段併在一起、跨到下一格或在文末遺漏。一般段落中的公式仍在原段落。未改讀取格式及上限。以合成文件重現後，macOS 讀取測試 682 項通過，另 18 項須在 Windows 執行。Windows 隔離、各平台檢查與獨立複核結果見 #26 和對應 PR。本批依使用者授權在台北時間 2027-01-03 16:00 前暫免 ai-review，未做的審查不記為通過。

- #18 修正 C# 日誌遺漏的第四碼，保留兩碼、三碼與未傳版本的行為。`c60028f` 本機 40 項通過、2 項限 Windows，[八項檢查](https://github.com/cct08311github/fast-common/actions/runs/53069009017)通過。已完成獨立 Code Review 及安全檢查，並依差異審查釐清版本欄與換版說明。本批 ai-review 未完成的部分經限時豁免，沒有列為通過。整合後的版本與驗收結果見 #18 的 PR。

- [#21 登記](https://github.com/cct08311github/fast-common/issues/21#issuecomment-8274019582)。畫廊的 `--png` 先在記憶體完成編碼，再將同目錄的暫存檔寫完並同步，最後取代指定圖片。寫入或取代失敗時保留原檔。若清理失敗可能留下暫存檔。中斷、重名與舊檔佔用已補測，見 [563cc09 的八項檢查](https://github.com/cct08311github/fast-common/actions/runs/53096463331)。獨立 Code Review 和安全檢查已完成，ai-review 經本批限時豁免，未列為通過。[PR #24](https://github.com/cct08311github/fast-common/pull/24) 已合併至 `cd298fd`。

- [#19 登記](https://github.com/cct08311github/fast-common/issues/19#issuecomment-8272391878)。輸入法一次確認超過 64 KiB 的文字可完整讀回。長度改變時重讀一次，仍不完整或超過 16 MiB 就保留原內容並通知呼叫端。讀取失敗與取消組字分開處理。長文字、邊界、重讀與失敗案例已補測，見 [b838b79 的八項檢查](https://github.com/cct08311github/fast-common/actions/runs/53096692746)。獨立 Code Review 與安全檢查已完成，[PR #23](https://github.com/cct08311github/fast-common/pull/23) 已合併至 `fed9ae7`。全版 ai-review 一度中斷，這批經授權限時豁免未完成部分，未列為通過。

- [#20 登記](https://github.com/cct08311github/fast-common/issues/20#issuecomment-8272882110)。macOS 上 `273a6ec` 在日誌就緒後首次寫入多配置一次，原測試量到 14 次，預期 13 次。`d749e30` 在初始化時取得並釋放計數鎖，保留原測試和門檻。macOS 兩種組態的配置測試、獨立 Code Review、安全檢查、程式差異審查及 [八項 CI](https://github.com/cct08311github/fast-common/actions/runs/53088779696) 通過。[PR #22](https://github.com/cct08311github/fast-common/pull/22) 已合併至 `6e4eed0`。本批全版及最後差異 ai-review 未完成部分經限時豁免。這裡的 `f60e38a` 是上一輪供工具固定的版本，未含這次修正。換用的提交由本批修正整合後另行確認。

- 功能都在 `main`：`protocol`、`look`、`data`、`sandbox`、`read`、`ocr`、`probe`、`ui`、`log`、`public-check`。`page` 是試作。
- 審查：做過哪幾輪、結果與改了什麼，見 [reviews/65332d9.md](reviews/65332d9.md)；每一段審的是哪個提交，只在審查工具的收據裡。第十一輪審的是 `f60e38a` 的全部程式碼（46 段），以及它和先前 `main` 的差異（4 段），收據都已核實，沒有必修；接受的低風險項目由使用者保管，留到下一版修。
- 只有一個檔案要由使用者自己確認：`ocr/tests/page.gray.gz`，自造的測試圖片，SHA-256 `250b4d20a2399e04bccb884380216651b27b4af08dc6f86b8057403da25ff1cf`。

## 下一步

1. 等 #18 合併並核對主線後，使用這批修正的工具固定該 PR 驗收過的來源提交。FastRemote 由該庫 #35 追蹤。FastPdf 的 `ProblemLog` 已自行寫出四碼。換版注意事項見下一節，`--request` 的答案格式改了，兩邊都要換。
2. 下一版：修使用者保管的清單裡接受的項目，整理成一批再改。改完先做 code review 與安全檢查，通過才用 ai-review 審整版；做法、段數與收據以當時的審查技能條文為準，直接以 `main` 為目標不能代替整版。`ocr/tests/page.gray.gz` 要由使用者確認。合併與發佈前先問使用者。
3. 先在 Windows 實際推送一次測試 hook（正常內容放行、假金鑰擋下），再更新其他七個儲存庫的 `.githooks/pre-push`。它們沒有自己的 `check.py`，由 hook 下載固定提交的那一份並核對 SHA-256，所以**不可整份換成這裡的**：下載與核對的部分要留著。要換的有四處：提交編號（連同註解裡的連結）用上面定案的那一個；SHA-256 是那個提交裡 `public-check/check.py` 的；參數檢查（`case $# in` 那一段，會把遠端位址交給 `check.py`）與試用 Python 的方式照這裡的寫法，並用試出來的那個 Python 核對與執行。換完在該儲存庫試三種情況：正常內容放行、假金鑰擋下、SHA-256 不符時停下。fast-pdf 換上後，三個加密的測試 PDF 可能要列入 `.public-check-allow` 的 `author`。同時把 AGENTS.md 的審查規則（「進行中」一條、長期規則第三條，共兩處）換成這裡的寫法：這裡先改了，其他七個還是舊的「Fable 與 Gemini 各自審查」。
4. 和 FastPdf 商定 `page/DESIGN.md`。FastProbe 已在目標電腦執行（2026-12-28）：最嚴格隔離可用，要擋的動作全部擋下。
5. 選做：FastRead 每秒讀約 46 MB 的活頁簿內容，還可以加快。

## 工具換提交時會碰到的改變

- `log/csharp` 的 `version` 現在寫出傳入的全部版本欄位。讀日誌時要容許同一檔案裡的舊資料只有兩碼或三碼，不能把缺少的第四碼當成零。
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
- 第七輪之後：
  - `sandbox`：沒有權限清單的資料夾回 `Folder` 步驟、代碼 1336；資料夾上直接設了只限內容的拒絕時回 5；剛寫的權限兩次都被別的程式蓋掉時回 170。資料夾開不起來的其他原因（例如唯讀磁碟）照實回報 Windows 的代碼，不再是參數錯誤 87。資料夾正被改名或刪除時最多等約 1 秒。C# 的大小上限是負數時擲出例外；同一個 `Isolated` 第二次呼叫 `Exchange` 擲出 `InvalidOperationException`。
  - `log`：不在 Cargo 套件位置的絕對路徑，比 `src` 深一層以上的檔案只留檔名。`CatchCrashes`、`catch_crashes` 第二次起不做事。
  - `protocol`：等級不符的呼叫端，讀到長度就斷線。資料夾狀態的順序是 `dirty`、`unknown`、`open`、`closed`；有另一份 FastEdit 在執行時不說 `open`。跨磁碟搬移比大小與 2 秒內的時間，覆寫前比內容。用 `--request` 查到的搜尋編號，程式重新啟動後仍要能 `open_item`，做不到回代碼 7。以系統管理員身分執行的程式收到 `--request` 回代碼 7。啟動的程式會繼承呼叫端可繼承的控制代碼，呼叫端不要留著這種代碼。C# 先查編號（代碼 1），null 元素與未定義的比較值拒絕。
  - `read`：投影片隱藏的圖形與群組，文字標成隱藏。超過 255 個字元的數字格式不顯示。壓縮檔裡有內容的資料夾項目、Word 文字元素裡還有元素的檔案都拒絕。
  - `ocr`：單一字元超過 255 位元組時 `OcrFormat.Write` 擲出 `ArgumentException`。長邊超過 2,000 像素會縮小，很長的截圖可能漏掉小字。
  - `page`：要求停止後收到的圖片會丟棄，`Draw` 回 `Stopped`。
  - `ui`：第一下沒選到的雙擊，第二下算新的按下；指令列或清單面板每次出現時先呼叫 `CommandList::appear`。不是有限數字的位置不收，線寬畫 1 像素，換行寬度視為不限。
  - `public-check`：換版後可能出現新的發現；認不出的二進位檔會多列一些請人查看。
  - 建置：`AllowUnsafeBlocks` 只在需要的 C# 專案開啟；`cargo deny` 也擋停止維護的相依套件。
- 第八輪之後：
  - `read`：投影片與它的備註、註解，文字元素裡還有元素的檔案都拒絕（和 Word 一樣）。
  - `log`、`protocol`：C# 組件的系統元件只從 Windows 系統資料夾載入。這是組件層級的設定：用專案參考沒有影響；若把原始檔直接編進工具自己的組件，工具的其他 DLL 要自己註明搜尋位置。
  - `public-check`：換版後可能出現新的發現。
- 第九輪之後：
  - `protocol`：`--request` 的答案改成前面有 4 位元組長度，和具名管道相同；程式不再關閉標準輸入與輸出，呼叫端照長度讀完就好。工具的程式不用改，但呼叫端與被呼叫端都要換到這一版：FastPdf 1.8.0、1.8.1 用的是舊格式，不要用 `--request` 呼叫它們。工具仍要最先呼叫 `StandardRequest.Read`／`from_input`。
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
| 讀取程式啟動失敗時，不延長逾時、不放寬隔離、不修改已簽署的檔案 | 一般隔離仍讀得到使用者的登錄設定 |

## 未解決與待確認

- FastFiles 接協定時，識別碼要依上面的位元組順序；它畫面上顯示的檔案編號是另一種順序，不可直接拿來用（請 Codex 處理）。
- `data/version-names.json` 的新版要由 FastFiles 補齊 [data/README.md](../data/README.md)「Not settled yet」列的規則與案例（請 Codex 處理）。
- 測試 `BadCallersHarmNobodyElse` 以前偶爾逾時，原因沒有證實；再發生時要查，不可只重跑。
- 工具接讀取程式只用最嚴格隔離；啟動失敗就不提供該功能，不退回一般隔離或主程式。
- 真實的注音選字還沒在 `ui` 測過；`public-check` 的 hook 還沒在 Windows 執行過。
- Rust 畫面元件若超過約 8,000 行，或需要支援螢幕報讀，要重新評估是否改用 C# 畫面。
