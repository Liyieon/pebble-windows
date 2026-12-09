# Pebble（非官方 Windows 版）

在 Windows 上盯著你的 Claude Code 工作階段：做完或需要你同意時，螢幕上方中央的小膠囊會長出來，可以直接按「允許／拒絕」，一鍵回到那個工作階段。

改寫自 [Perch](https://github.com/asafofer/perch)（作者 Asaf Ofer，MIT 授權）。這是獨立的非官方移植，與原作者無關；原作的版權聲明保留在 [LICENSE](LICENSE)。

> 狀態：v0.1 草稿。核心邏輯有單元測試；Windows 介面部分還沒在真正的 Windows 上跑過。

## 功能（v0.1）

| 功能 | 說明 |
|---|---|
| 工作階段清單 | 讀取 `%USERPROFILE%\.claude\projects` 兩週內的對話紀錄，依「需要你／今天／更早」分組，可輸入文字篩選 |
| 即時狀態 | 開啟後在 `~/.claude/settings.json` 加入 hooks，Claude Code 一開始、做完、需要同意時立刻通知（第一次會備份成 `settings.json.before-pebble`）|
| 從膠囊回答 | Claude 桌面版的請求可直接允許、拒絕或選答案；終端機裡的請求只顯示，請到終端機回答（與 Perch 相同的設計，避免卡住終端機）|
| 回到工作階段 | 桌面版用 `claude://` 連結開啟；終端機會把視窗叫到前面；沒人在跑的工作階段會用 `claude --resume` 在 Windows Terminal 重新開啟 |
| 系統匣 | 開關即時狀態、開機啟動、結束 |

## 快捷鍵

| 動作 | 按鍵 |
|---|---|
| 打開／關閉清單 | `Ctrl+Alt+P`，或滑鼠移到膠囊上 |
| 允許／拒絕（膠囊顯示請求時） | `Ctrl+Alt+Y` / `Ctrl+Alt+N` |
| 前往該工作階段 | `Ctrl+Alt+Enter` |
| 收起 | `Ctrl+Alt+.` 或 `Esc` |
| 清單中：選擇、前往、允許／拒絕 | `↑` `↓`、`Enter`、`A` / `D` |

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
| `src/Pebble.Core` | 對話紀錄解析、hook 事件、狀態合併、hook 安裝、本機伺服器。純邏輯，有測試 |
| `src/Pebble` | WPF 外殼：膠囊視窗、WebView2、快捷鍵、系統匣、切換視窗 |
| `src/Pebble/ui` | 介面（純 HTML/CSS/JS）|
| `src/PebbleHook` | `pebble-hook.exe`，Claude Code 的 hook 呼叫它，把事件轉給 Pebble |
| `tests/` | xUnit 測試 |

## 移除

系統匣 → 取消勾選「即時狀態」（會從 `settings.json` 拿掉 Pebble 的項目）→ 結束。設定都在 `%APPDATA%\Pebble` 與 `%LOCALAPPDATA%\Pebble`。
