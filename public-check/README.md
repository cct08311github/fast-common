# 推送前的公開內容檢查

推上公開儲存庫的內容收不回來：之後刪掉，舊提交與 PR 仍看得到。所以在推送之前擋下。

## 三道關卡

| 時間 | 誰檢查 | 擋得住嗎 |
| --- | --- | --- |
| 推送之前 | `.githooks/pre-push` 執行 `check.py` | 擋得住，內容不會離開電腦 |
| 推送當下 | GitHub 的 push protection | 只認得常見服務的金鑰 |
| 推送之後 | GitHub Actions 的 `public-check` | 只能通知，內容已經公開。沒過的 PR 會顯示未通過；會不會擋合併由該儲存庫的規則決定 |

每份複製下來的儲存庫都要開啟一次。Git 不會自動執行儲存庫裡的程式：

```
git config core.hooksPath .githooks
```

切到沒有 `.githooks` 的舊分支時，Git 找不到 hook，推送不會被檢查，也不會有任何提示。推送前先把 `main` 合併進來，或在本儲存庫手動執行 `main` 上的檢查（檢查本機全部分支與標籤的歷史，例外清單用目前提交裡的那一份，不採用 `reviewed`）：

```
git fetch origin
git show origin/main:public-check/check.py > "$(git rev-parse --git-dir)/public-check.py" && python3 "$(git rev-parse --git-dir)/public-check.py" history
```

`main` 上有 `check.py` 之後這個指令才能用；在那之前它會在第二行以錯誤結束，什麼都沒查。檔案存在 `.git/` 裡，不會留下未追蹤的檔案。

## 檢查什麼

這次推送的每一個提交，包括之後又刪掉的內容：提交者信箱、提交訊息、標籤、分支名稱、檔名、檔案內容，以及 Word、Excel、PowerPoint、OpenDocument 裡的文字（含註解與處理指示）、連結、元素與屬性的名稱、命名空間網址、內嵌檔案與作者。作者欄位在屬性檔（`docProps/`、`meta.xml`、`.psmdcp`）不論命名空間前綴；屬性形式的作者只看標籤裡的。內嵌檔案的名稱也套用 `file-name` 規則。副檔名不是 XML、但內容以 `<` 開頭的部分，也當 XML 讀。檔名、分支名稱與 Office 檔裡的名稱不是 UTF-8 時，另以 Big5（cp950）、GB18030 等編碼解讀後查找。「已經公開」以推送時遠端位址實際有的為準（用 `git ls-remote` 詢問），不看先前抓下來的分支，其他遠端不算。問不到時，只認 Git 告訴 hook 的舊編號。

| 規則 | 內容 |
| --- | --- |
| `secret` | 私鑰與常見服務的金鑰 |
| `commit-email` | 提交者不是 GitHub 的 noreply 信箱 |
| `email` | 信箱，`example.com`、`.test` 等保留名稱除外 |
| `private-address`、`private-host` | 內網位址（10、172.16 到 172.31、192.168）與 `.corp`、`.lan`、`.internal`、`.intranet` 主機名稱 |
| `home-folder` | 含使用者名稱的資料夾、外接硬碟路徑（照這個寫法的 `/Volumes/` 只放過 `http`、`https` 網址裡緊接在英數字、`_`、`.`、`-` 之後的；其他大小寫緊接在英數字、`_`、`.`、`-` 之後的視為網址路徑） |
| `project-link` | 私人對話與專案的連結 |
| `file-name` | 憑證、密碼庫、遠端桌面設定、郵件、記憶體傾印等檔案 |
| `author`、`unreadable` | Office 與 PDF 的作者；打不開、某部分超過 64 MiB 或用了 stored、deflate 以外壓縮法的 Office 檔 |
| `private-term` | 私人字詞清單裡的字 |

結果只寫規則與位置，不寫找到的內容，因為檢查結果本身也可能公開。檔名本身命中規則時，改寫內容物件編號（用 `git ls-tree -r <提交>` 查是哪個檔案）；不可列印字元會跳脫。檢查看的是實際會推送的物件，不套用 `git replace`。

## 私人字詞清單

公司名稱、同事姓名、內部系統名稱這類字，程式不可能事先知道，寫進儲存庫又等於公開。清單只放在自己的電腦：`private-terms.txt`，與儲存庫資料夾並排，一行一個，`#` 開頭是註解。八個儲存庫共用同一份。依序找下面三處，用第一個存在的檔：目前工作目錄旁、主工作樹旁（從 linked worktree 推送時）、上層專案旁（在子模組裡推送時）。也可以用環境變數 `FAST_PRIVATE_TERMS_FILE` 指定位置，或用 `FAST_PRIVATE_TERMS` 直接給內容。GitHub 上用同名的 Actions secret。

沒有清單時仍會檢查其他規則，並寫出 `WITHOUT the list of private terms`，推送不會因此被擋下（別人複製的儲存庫本來就沒有這份清單）。有清單的電腦，每次推送都要看到最後一行寫著 `N private terms`，N 是清單裡的字詞數；不是的話，代表沒找到清單或讀到另一份。

超過三個字元的字詞，在程式名稱裡也找得到：大小寫換段處（`someAcmeClient`、`ACMEClient`）與字母和數字相接處（`2acme`、`ACME2`、`Acme1Client`）都算分開。前後直接接同樣大小寫字母的不算。

文字裡的 `\uXXXX`、`\u{...}`、`\UXXXXXXXX`、`&#...;`、寫成反斜線接 `n`、`t`、`r` 的換行、Tab、歸位（反斜線本身也可以是上述寫法）、終端機控制碼（顏色、游標等 `ESC [` 序列、字元集選擇與 `ESC ]` 標題或連結；標題或連結的結尾只認真正的字元、`\a`、`\x07`、`\u0007`、`\007`、`%07`、`&#7;`、`\u{7}`，以及 ESC 接反斜線，而且要和開頭的 ESC 用同一類寫法；ESC 是真正的字元，或寫成 `\x1b`、`\u001b`、`\u{1b}`、`\033`、`\33`、`\e`、`\E`、`^[`、`%1B`、`&#27;`、`&#x1B;`、`#x1B`），以及網址的百分號編碼（只還原一次，只認有效的 UTF-8），會先還原，再用全部規則找一次；控制碼換成空白與整個刪掉（字詞中間夾顏色碼）兩種都查，原文照樣查。網址路徑部分（`?`、`#` 之前）用百分號寫的斜線視為網址自己的，不當成使用者資料夾。二進位檔不做還原。其他寫法的跳脫不還原。

全是數字的私人字詞只找前後不接英文字母或數字的，免得在雜湊裡誤報。

除了二進位檔與 PDF（以及開頭是 `%PDF` 的檔案），開頭是常見圖片或壓縮檔格式的檔案，以及開頭有 UTF-16、UTF-32 標記但控制字元很多的檔案，也會列出檔名請人查看。

## 誤報

確認過可以公開的內容，寫進儲存庫根目錄的 `.public-check-allow`，每行 `規則 檔案樣式 正規表示式`，要符合整段找到的內容。例外只對找到它的地方有效：同一段內容在別處用還原才看得出的寫法出現時，仍會擋下。檢查以推送的提交裡那一份為準，還沒提交的不算。`reviewed <完整提交編號>` 表示那個提交以前的歷史已經看過。可以寫例外的規則只有 `secret`、`email`、`private-address`、`private-host`、`home-folder`、`project-link`、`file-name`、`author`。`commit-email`、`unreadable`、`private-term` 沒有例外，寫進檔案會讓檢查以錯誤中止。

工作階段連結（`claude.ai/code/session_…`）刻意不擋：開啟需要該帳號，而且是提交訊息的固定標示。

不要用 `git push --no-verify` 跳過。

## 擋不住的

- 這個檢查防的是不小心推出去。擋得住的是本文逐項列出的寫法；沒有列出的寫法，以及刻意混用兩種以上來隱藏的內容，不保證擋得住，仍要人看。
- 網址路徑裡的資料夾名稱不當成使用者資料夾，直接寫出或用百分號寫都一樣。
- Git LFS 只檢查儲存庫裡的指標檔，LFS 的內容不查。
- 設定 `core.hooksPath` 之後，原本放在 `.git/hooks` 的 hook（包括 Git LFS 的 `pre-push`）不再執行。
- 圖片與 PDF 裡的字、加密 PDF 的作者、壓縮檔裡的檔案。會列出檔名，要自己看過。
- `.xlsb` 裡的二進位部分與舊式的 `.xls`、`.doc`、`.ppt` 不查信箱，也不查註解等作者；舊式檔案的文件作者同樣不查。
- Office 檔的人名欄位只認列出的元素與屬性。屬性檔（`docProps/`、`meta.xml`、`.psmdcp`）以外的位置，要用慣用的命名空間前綴才認得出。自訂屬性（`docProps/custom.xml`）裡的人名不當作作者。
- Office 檔的 ZIP 註解，以及 ZIP 前後附加的資料，不檢查。
- PDF 的作者只看直接寫出的；用間接參照或寫在壓縮串流裡的看不到。每個新的 PDF 都會列出檔名，請人查看。
- 二進位檔裡很短的私人字詞（UTF-8 不超過 4 個位元組，例如一個中文字或四個英文字母）刻意不報，因為壓縮資料常碰巧拼出來。
- 三個英文字母以內的字詞連在其他英文字裡（只找獨立的字，否則每段金鑰雜湊都會誤報），以及中間換行的中文字詞。
- 換句話說的公司資訊，例如流程、數字、尚未修正的弱點。仍要人看。
- 沒有開啟 hook 的電腦、在 GitHub 網頁上直接編輯、PR 與議題的留言。

## 手動執行

```
python3 public-check/check.py tree        # 目前的全部檔案
python3 public-check/check.py history     # 全部分支與標籤的歷史
python3 public-check/test_check.py        # 測試
```

需要 Python 3.10 以上，不用安裝套件。改了 `check.py` 之後，其他儲存庫的 `.githooks/pre-push` 要換成新的提交編號與 SHA-256 才會用到。`pre-push` 後面要接遠端位址，也就是 Git 給 hook 的第二個參數：`set -- pre-push "$2"`。
