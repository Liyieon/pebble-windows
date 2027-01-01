# Pebble（非官方 Windows 版）

在 Windows 上盯著你的 Claude Code 工作階段：做完或需要你同意時，螢幕上方中央的小膠囊會長出來，可以直接按「允許／拒絕」，一鍵回到那個工作階段。

改寫自 [Perch](https://github.com/asafofer/perch)（作者 Asaf Ofer，MIT 授權）。這是獨立的非官方移植，與原作者無關；原作的版權聲明保留在 [LICENSE](LICENSE)。

> 狀態：v0.4。核心邏輯有單元測試，介面在 Windows 11 上跑過。

## 功能

| 功能 | 說明 |
|---|---|
| 工作階段清單 | 讀取 `%USERPROFILE%\.claude\projects` 兩週內的對話紀錄，依「需要你／今天／更早」分組，可輸入文字篩選 |
| 即時狀態 | 開啟後在 `~/.claude/settings.json` 加入 hooks，Claude Code 一開始、做完、需要同意時立刻通知（第一次會備份成 `settings.json.before-pebble`）|
| 從膠囊回答 | Claude 桌面版的請求可直接允許、拒絕或選答案；終端機裡的請求只顯示，請到終端機回答（與 Perch 相同的設計，避免卡住終端機）|
| 回到工作階段 | 桌面版用 `claude://` 連結開啟；終端機會把視窗叫到前面；沒人在跑的工作階段會用 `claude --resume` 在 Windows Terminal 重新開啟 |
| 用量與費用 | 膠囊顯示今日用量（可在設定頁關閉）；清單顯示今日總量，以及每個工作階段的用量、估計費用和上下文用了幾成。包含子助手與背景工作階段，同一則回答只算一次 |
| 用量頁 | 清單右上角的長條圖按鈕。今日（每小時）、7 天、30 天的用量，以及專案和模型排行。專案是工作階段打開時的資料夾 |
| 提醒 | 每日用量到你設的上限（美元估計值或 tokens）的 80% 和 100%、正在用的對話上下文到 80% 時，由 Pebble 角色說一聲。每件事每天只說一次；有請求在等你回答時不會出現 |
| 背景工作階段 | 其他程式用 SDK 或 `claude -p` 開的工作階段（例如 claude-mem 的觀察者）預設不列出，除非它在等你回答；可在設定頁打開「顯示背景工作階段」|
| 設定頁 | 清單右上角的設定按鈕。即時狀態、每日用量上限、上下文提醒、膠囊上的今日用量、背景工作階段、偶爾說話、開機啟動 |
| 系統匣 | 打開清單、用量頁、設定頁，結束 Pebble |

### 費用怎麼估

照 [Anthropic API 定價](https://platform.claude.com/docs/en/about-claude/pricing)換算，只是參考值：訂閱方案不是這樣收費。用到沒有定價的模型時會顯示「估計至少」。內建價格在 `src/Pebble.Core/prices.json`（2027-01-01 查的）。價格變動或有新模型時，在 `%APPDATA%\Pebble\prices.json` 放同樣格式的檔案，只寫要改的模型，重新啟動後生效；過去的費用也會照新價格重算。

```json
{ "models": { "claude-opus-5-6": { "input": 4, "output": 20, "cacheRead": 0.2, "context": 1000000 } } }
```

單位是每百萬 tokens 的美元。`input`、`output` 必填；`cacheRead` 不寫就是 `input` 的十分之一。

## 快捷鍵

| 動作 | 按鍵 |
|---|---|
| 打開／關閉清單 | `Ctrl+Alt+P`，或滑鼠移到膠囊上 |
| 允許／拒絕（膠囊顯示請求時） | `Ctrl+Alt+Y` / `Ctrl+Alt+N` |
| 前往該工作階段 | `Ctrl+Alt+Enter` |
| 收起 | `Ctrl+Alt+.` 或 `Esc` |
| 清單中：選擇、開啟 | `↑` `↓`、`Enter`（需要你的項目會打開它的卡片，在卡片上才允許／拒絕）|

## 跟 Mac 版的對應

| Perch (macOS) | Pebble |
|---|---|
| 瀏海面板 (AppKit) | 螢幕上方中央的無邊框視窗 (WPF) |
| WKWebView 介面 | WebView2 介面（`src/Pebble/ui`）|
| Unix socket `~/.config/perch/perch.sock` | `127.0.0.1` 隨機埠＋密鑰，記在 `%APPDATA%\Pebble\server.json` |
| `~/.config/perch/hook`（sh + curl）| `pebble-hook.exe` |
| 切到 Terminal/iTerm 的確切分頁 | 先切到視窗（分頁之後再做）|

## 還沒做（之後的版本）

Codex、Cursor、OpenCode 等其他 agent；從膠囊回覆訊息；切到 Windows Terminal 的確切分頁；「離開一段時間後回來」卡片；角色與顏色；自動更新；正式圖示。

## 需要在 Windows 上確認的猜測

1. Claude 桌面版在 Windows 存工作階段清單的位置（目前假設 `%APPDATA%\Claude\claude-code-sessions`）。
2. Claude Code 在 Windows 用哪個 shell 執行 hook 指令（路徑用 `/`，cmd 與 Git Bash 應該都能用）。
3. Windows Terminal 裡從 shell 往上找得到視窗。

## 建置

需要 Windows 10/11、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)、WebView2 Runtime（Windows 11 內建）。

```powershell
dotnet test tests/Pebble.Core.Tests        # 邏輯測試（Linux/Mac 也能跑）
dotnet run --project src/Pebble            # 執行
# 打包成單一 exe：
dotnet publish src/PebbleHook -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
dotnet publish src/Pebble  -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

推到 GitHub 後，`.github/workflows/build.yml` 會在雲端編譯並提供 `Pebble-win-x64` 下載。

## 專案結構

| 路徑 | 內容 |
|---|---|
| `src/Pebble.Core` | 對話紀錄解析、hook 事件、狀態合併、用量統計與價格、hook 安裝、本機伺服器。純邏輯，有測試 |
| `src/Pebble` | WPF 外殼：膠囊視窗、WebView2、快捷鍵、系統匣、切換視窗 |
| `src/Pebble/ui` | 介面（純 HTML/CSS/JS）|
| `src/PebbleHook` | `pebble-hook.exe`，Claude Code 的 hook 呼叫它，把事件轉給 Pebble |
| `tests/` | xUnit 測試 |

## 會動到電腦的哪些地方

Pebble 不會刪除或修改你的專案檔案，對話紀錄只讀不寫。它會碰到的只有：

| 位置 | 做什麼 | 什麼時候 |
|---|---|---|
| `%USERPROFILE%\.claude\projects\*.jsonl`、`%APPDATA%\Claude\claude-code-sessions` | 只讀取；對話紀錄只讀新增的部分 | 有更新時（最多每 5 秒一次），另外每 60 秒檢查一次 |
| `%APPDATA%\Pebble\server.json` | 寫入連接埠與密鑰，結束時刪掉 | 啟動／結束 |
| `%APPDATA%\Pebble\usage.db` | 每則回答的 token 數、時間、模型、估計費用、工作階段編號和它的資料夾，以及每個紀錄檔的路徑和讀到哪裡。不含對話內容；對話紀錄刪掉後，這裡的統計還在 | 有更新時 |
| `%APPDATA%\Pebble\alerts.json` | 每日用量上限、要不要提醒上下文，以及今天提醒過什麼 | 改設定或提醒時 |
| `%APPDATA%\Pebble\prices.json` | 只讀取你自己放的價格檔 | 啟動 |
| `%LOCALAPPDATA%\Pebble\WebView2` | 介面的瀏覽器快取 | 啟動 |
| `%USERPROFILE%\.claude\settings.json` | 加入或移除 Pebble 的 hooks；其他設定和別人的 hooks 保持不變。第一次改之前備份成 `settings.json.before-pebble`，每次改之前另存 `settings.json.pebble-previous`。檔案有註解或格式不標準時不會改 | 只有你打開「即時狀態」時 |
| 登錄檔 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Pebble` 值 | 開機啟動 | 只有你勾選「開機時啟動」時 |
| 網路 | 只聽本機 `127.0.0.1`，需要密鑰，外部連不進來；不會連上網 | 開著時 |
| 開啟程式 | `claude://` 連結、把終端機視窗叫到前面，或用 Windows Terminal 執行 `claude --resume <id>` | 只有你按「前往」時 |
| `%APPDATA%\Pebble\outbox\*.txt` | 暫存你要傳給 Claude 的訊息，終端機一讀到就刪掉 | 只有你按「送出」時 |
| 剪貼簿 | 工作階段還開著時，把你的訊息放進剪貼簿，再把它的視窗叫到前面，由你貼上 | 只有你按「送出」時 |
| 傳訊息給 Claude | 選「Claude 桌面版」：開 `claude://code/new?q=…&folder=…`，桌面版會先請你確認資料夾，按 Enter 才送出。選「終端機」且工作階段已關閉時，用 Windows Terminal 執行 `claude --resume <id> "<你的訊息>"`；Claude 照常在終端機裡問你權限 | 只有你按「送出」時 |
| `%APPDATA%\Pebble\quiet`、`show-background`、`hide-usage`、`clear-window-2.*`、`error.log` | 記住「Pebble 偶爾說話」關閉、要不要列出背景工作階段、要不要在膠囊顯示今日用量、透明視窗能不能用、錯誤紀錄 | 需要時 |

允許／拒絕只會送給 Claude 桌面版的請求，而且要你按按鈕或 `Ctrl+Alt+Y`／`Ctrl+Alt+N`。

## 移除

1. 設定頁 → 關閉「即時狀態」（只拿掉 Pebble 的 hooks）與「開機時啟動」。
2. 系統匣 → 結束。
3. 刪掉解壓縮的資料夾，以及 `%APPDATA%\Pebble`、`%LOCALAPPDATA%\Pebble`。

**請先做第 1 步再搬動或刪除 Pebble 資料夾**：hooks 記的是 `pebble-hook.exe` 的位置，找不到它時 Claude Code 會顯示 hook 錯誤（不影響工作）。真的出問題時，可以把 `settings.json.before-pebble` 改回 `settings.json` 還原。
