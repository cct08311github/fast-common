# 推送前的公開內容檢查

推上公開儲存庫的內容收不回來：之後刪掉，舊提交與 PR 仍看得到。所以在推送之前擋下。

## 三道關卡

| 時間 | 誰檢查 | 擋得住嗎 |
| --- | --- | --- |
| 推送之前 | `.githooks/pre-push` 執行 `check.py` | 擋得住，內容不會離開電腦 |
| 推送當下 | GitHub 的 push protection | 只認得常見服務的金鑰 |
| 推送之後 | GitHub Actions 的 `public-check` | 只能通知，內容已經公開，但不會合併進 `main` |

每份複製下來的儲存庫都要開啟一次。Git 不會自動執行儲存庫裡的程式：

```
git config core.hooksPath .githooks
```

## 檢查什麼

這次推送的每一個提交，包括之後又刪掉的內容：提交者信箱、提交訊息、標籤、分支名稱、檔名、檔案內容，以及 Word、Excel、PowerPoint、OpenDocument 裡的文字、連結、內嵌檔案與作者。「已經公開」以推送時遠端位址實際有的為準（用 `git ls-remote` 詢問），不看先前抓下來的分支，其他遠端不算。問不到時，只認 Git 告訴 hook 的舊編號。

| 規則 | 內容 |
| --- | --- |
| `secret` | 私鑰與常見服務的金鑰 |
| `commit-email` | 提交者不是 GitHub 的 noreply 信箱 |
| `email` | 信箱，`example.com`、`.test` 等保留名稱除外 |
| `private-address`、`private-host` | 內網位址（10、172.16 到 172.31、192.168）與 `.corp`、`.lan`、`.internal`、`.intranet` 主機名稱 |
| `home-folder` | 含使用者名稱的資料夾、外接硬碟路徑 |
| `project-link` | 私人對話與專案的連結 |
| `file-name` | 憑證、密碼庫、遠端桌面設定、郵件、記憶體傾印等檔案 |
| `author`、`unreadable` | Office 與 PDF 的作者；打不開的 Office 檔 |
| `private-term` | 私人字詞清單裡的字 |

結果只寫規則與位置，不寫找到的內容，因為檢查結果本身也可能公開。檔名本身命中規則時，改寫內容物件編號（用 `git ls-tree -r <提交>` 查是哪個檔案）；不可列印字元會跳脫。檢查看的是實際會推送的物件，不套用 `git replace`。

## 私人字詞清單

公司名稱、同事姓名、內部系統名稱這類字，程式不可能事先知道，寫進儲存庫又等於公開。清單只放在自己的電腦：`private-terms.txt`，與儲存庫資料夾並排，一行一個，`#` 開頭是註解。八個儲存庫共用同一份。也可以用環境變數 `FAST_PRIVATE_TERMS_FILE` 指定位置，或用 `FAST_PRIVATE_TERMS` 直接給內容。GitHub 上用同名的 Actions secret。

沒有清單時仍會檢查其他規則，並寫出 `WITHOUT the list of private terms`。

## 誤報

確認過可以公開的內容，寫進儲存庫根目錄的 `.public-check-allow`，每行 `規則 檔案樣式 正規表示式`，要符合整段找到的內容。檢查以推送的提交裡那一份為準，還沒提交的不算。`reviewed <完整提交編號>` 表示那個提交以前的歷史已經看過。`private-term` 沒有例外。

不要用 `git push --no-verify` 跳過。

## 擋不住的

- 圖片與 PDF 裡的字、加密 PDF 的作者、壓縮檔裡的檔案。會列出檔名，要自己看過。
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
