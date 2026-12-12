<div align="center">

<img src="docs/icon.png" alt="Swiftlet icon" width="128">

# Swiftlet

[![CI](https://github.com/coldhighsun/Swiftlet/actions/workflows/ci.yml/badge.svg)](https://github.com/coldhighsun/Swiftlet/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/coldhighsun/Swiftlet/graph/badge.svg)](https://codecov.io/gh/coldhighsun/Swiftlet)
[![Tests](https://img.shields.io/badge/tests-3100-brightgreen)](https://github.com/coldhighsun/Swiftlet/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/coldhighsun/Swiftlet)](https://github.com/coldhighsun/Swiftlet/releases/latest)
[![Latest Pre-release](https://img.shields.io/github/v/release/coldhighsun/Swiftlet?include_prereleases&label=pre-release)](https://github.com/coldhighsun/Swiftlet/releases)
[![GitHub All Releases](https://img.shields.io/github/downloads/coldhighsun/Swiftlet/total)](https://github.com/coldhighsun/Swiftlet/releases)
[![Open Issues](https://img.shields.io/github/issues/coldhighsun/Swiftlet)](https://github.com/coldhighsun/Swiftlet/issues)
[![Last Commit](https://img.shields.io/github/last-commit/coldhighsun/Swiftlet)](https://github.com/coldhighsun/Swiftlet/commits/main)
[![GitHub Stars](https://img.shields.io/github/stars/coldhighsun/Swiftlet?style=flat)](https://github.com/coldhighsun/Swiftlet/stargazers)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey)](https://github.com/coldhighsun/Swiftlet)

[English](README.md) | [简体中文](README.zh-CN.md) | 繁體中文

</div>

---

基於 [.NET 11](https://dotnet.microsoft.com/) 與 [Avalonia 12](https://avaloniaui.net/) 打造的跨平台桌面郵件用戶端：快速、注重隱私。  
把所有 IMAP/SMTP 信箱彙集到一個統一收件匣，瞬間搜尋多年的郵件，而且所有資料都加密儲存在你自己的電腦上。  
**選用的 AI 功能**可以幫你摘要、翻譯、寫信和為郵件加標籤，既可以用雲端服務，也可以用在你自己電腦上執行的模型。

## ✨ AI 由你作主

Swiftlet 可以讓 AI 模型幫你處理郵件。新增服務之前它一直是關閉的，而且可以完全在你自己的電腦上執行。

| | 能做什麼 |
|---|---|
| 📝 **摘要** | 用你選擇的語言概括長郵件的重點。 |
| 🌐 **翻譯** | HTML 郵件保留原有排版、連結和樣式。譯文會儲存下來（與郵件一起加密），下次開啟這封郵件時直接顯示。 |
| ✍️ **寫作輔助** | 潤飾、改為正式 / 簡潔 / 友善語氣、校對、譯成英文或中文，或依你的要點起草回覆。取代原文前先讓你預覽。 |
| 🏷️ **分類** | 建議標籤以及「需要回覆」「有截止日期」等狀態標記，也可以開啟新郵件自動加標籤。 |

- **模型任選**：Claude API，或任何 OpenAI 相容服務，包括 Ollama、LM Studio 等本機服務。
- **依功能指派模型**：可以新增多個服務，為每項功能單獨指定，例如翻譯用小巧的翻譯模型，其餘用通用模型。未指定服務的功能保持關閉。
- **主導權在你**：除了需要手動開啟的自動分類之外，只有你發起 AI 操作時郵件內容才會傳給服務。附件絕不傳送，API Key 儲存在系統金鑰鏈中。

<p align="center">
  <a href="docs/screenshots/zh-light-ai.png"><img src="docs/screenshots/zh-light-ai.png" width="440" alt="AI 設定：兩個本機模型，每項功能指定使用哪一個"></a>
  <a href="docs/screenshots/zh-light-ai-service.png"><img src="docs/screenshots/zh-light-ai-service.png" width="318" alt="編輯本機 AI 服務"></a>
  <br>
  <em>兩個本機模型各司其職：一個負責翻譯，另一個負責其餘功能（介面為簡體中文）</em>
</p>

## 螢幕截圖

> 所有截圖均使用虛構的示範帳號和郵件，介面語言為簡體中文。點擊圖片可檢視大圖。

| 淺色 | 深色 |
|:---:|:---:|
| [![統一收件匣與 HTML 郵件](docs/screenshots/zh-light-newsletter.png)](docs/screenshots/zh-light-newsletter.png) | [![深色主題，HTML 郵件同樣轉換](docs/screenshots/zh-dark-newsletter.png)](docs/screenshots/zh-dark-newsletter.png) |
| **統一收件匣、標籤與精美 HTML 郵件** | **深色郵件檢視：內文跟隨主題** |
| [![附圖表的 HTML 週報](docs/screenshots/zh-light-report.png)](docs/screenshots/zh-light-report.png) | [![深色主題下的週報](docs/screenshots/zh-dark-report.png)](docs/screenshots/zh-dark-report.png) |
| **混合清單中的帳號顏色標記與標籤** | **深色下排版與圖表依然清晰** |
| [![搜尋條件面板](docs/screenshots/zh-light-filter.png)](docs/screenshots/zh-light-filter.png) | [![附附件的訂單郵件](docs/screenshots/zh-light-order.png)](docs/screenshots/zh-light-order.png) |
| **帶篩選條件的全文搜尋** | **附件卡片位於內文下方** |
| [![設定](docs/screenshots/zh-light-settings.png)](docs/screenshots/zh-light-settings.png) | [![寫郵件視窗](docs/screenshots/zh-light-compose.png)](docs/screenshots/zh-light-compose.png) |
| **設定：語言、主題、六套配色** | **寫郵件視窗：純文字與 HTML 格式** |
| [![標籤頁](docs/screenshots/zh-dark-labels.png)](docs/screenshots/zh-dark-labels.png) | [![森林配色（深色）](docs/screenshots/zh-dark-forest.png)](docs/screenshots/zh-dark-forest.png) |
| **標籤頁：每個標籤的郵件統計** | **每套配色都有淺色與深色（森林，深色）** |

## 功能特色

**所有信箱，一個收件匣**
- 支援任意數量的 IMAP/SMTP 帳號：Gmail、Outlook / Microsoft 365、iCloud、QQ、163 等，內建服務商預設。
- 跨帳號統一收件匣、帳號顏色標記、拖曳調整帳號順序，以及可跨帳號使用的本機標籤。
- 封存、在資料夾間移動、多選刪除、「全部標為已讀」，操作先在本機生效，再在背景寫回伺服器。

**又快又即時**
- 收件匣使用 IMAP IDLE 推送，增量同步，每個帳號平行多個連線。
- 背景按由新到舊的順序下載完整歷史郵件，不影響新郵件到達。
- 已讀、星號狀態立即雙向同步。

**真正找得到的搜尋**
- 基於 SQLite FTS5 的全文索引，可依寄件者 / 收件者、主旨、日期範圍、附件、未讀、星號篩選。
- 在任意地址上選擇「顯示郵件」，即可看到與此人的全部往來。

**預設注重隱私與安全**
- 本機資料庫全部加密（ChaCha20-Poly1305），金鑰儲存在系統金鑰鏈（Windows DPAPI、macOS 鑰匙圈、Linux Secret Service）。
- HTML 郵件不會執行指令碼；遠端圖片預設攔截，可依郵件、寄件者或網域放行。
- 支援 OAuth 2.0 + PKCE（程式碼中不內建密鑰）或應用程式專用密碼。沒有中轉伺服器：Swiftlet 直接連線到你的郵件伺服器。

**舒適地閱讀**
- HTML 郵件算繪，深色模式跟隨主題，支援內嵌圖片，並能正確辨識 GBK / Big5 / Windows 字碼頁等編碼。
- 滑鼠停留預覽附件（圖片、文字、zip、docx / xlsx / pptx），安全地開啟和儲存。
- 通訊錄支援 vCard / CSV 匯入匯出，寫信時自動完成收件者。

**像原生應用程式一樣順手**
- 系統匣圖示帶未讀提示，新郵件彈出視窗支援快速操作，可選開機自動啟動與隱藏啟動。
- 簡體中文、繁體中文和英文介面，淺色 / 深色 / 跟隨系統，六套配色。
- 自動檢查更新，Windows 安裝程式經檢查碼驗證。

## 安裝

從 [Releases](https://github.com/coldhighsun/Swiftlet/releases/latest) 頁面下載適合你系統的安裝套件。

| 平台 | 安裝套件 | 說明 |
|---|---|---|
| Windows | `Swiftlet-Setup-vX.Y.Z.exe` | 目前使用者安裝，無需系統管理員權限，可自動更新 |
| Windows | `Swiftlet-vX.Y.Z-win-x64-portable.zip` | 自包含，解壓縮即用 |
| Windows | `...-portable-framework-dependent.zip` | 體積更小，需要安裝 .NET 11 x64 執行階段 |
| Linux | `Swiftlet-vX.Y.Z-linux-x64.tar.gz` | 自包含，需要系統提供 ICU 和 WebKitGTK |
| macOS | `Swiftlet-vX.Y.Z-osx-arm64.dmg` | Apple 晶片，macOS 15 及以上。僅臨時簽章：首次需在「系統設定 → 隱私權與安全性」中允許 |

可用同一發佈頁的 `SHA256SUMS.txt` 驗證下載的檔案。Windows 安裝程式尚未程式碼簽章，SmartScreen 可能會顯示提示。

### 執行環境

- Windows 需要 Microsoft Edge WebView2 執行階段來顯示 HTML 郵件（Windows 11 已內建）。
- Linux 需要 WebKitGTK；macOS 使用系統內建的 WebKit。

### 從原始碼建置執行

需要 [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0)（版本已固定在 `global.json`）和 git。必須完整複製（clone），因為版本號來自 git 標籤。

```powershell
git clone https://github.com/coldhighsun/Swiftlet.git
cd Swiftlet
dotnet build Swiftlet.slnx
dotnet run --project src/Swiftlet.Desktop
```

## 快速上手

1. 啟動 Swiftlet，點擊**新增帳號**。
2. 選擇服務商，或手動填寫 IMAP/SMTP 伺服器。Microsoft 帳號可透過瀏覽器登入；Gmail 和 iCloud 請先建立**應用程式專用密碼**（對話方塊中有對應頁面的連結）。
3. Swiftlet 先同步最新郵件，再在背景繼續下載更早的郵件。
4. 點擊搜尋框旁的篩選按鈕進行進階搜尋，右鍵點擊帳號進入帳號設定，點擊齒輪圖示開啟設定，調整語言、主題、AI 與隱私選項。

## 隱私

郵件、聯絡人和設定都儲存在你的電腦上。Swiftlet 只會連線到你設定的郵件伺服器；如果你啟用，還會存取 GitHub 檢查更新，以及你自己選擇的 AI 服務。詳見 [PRIVACY.md](PRIVACY.md) 與 [TERMS.md](TERMS.md)。

## 專案狀態與已知限制

Swiftlet 仍處於早期版本。大部分功能有自動化測試涵蓋，但並非每個服務商和平台都在真實伺服器和桌面上驗證過，其中 Windows 與 Gmail 使用最多。已知不足：暫不同步草稿，「使用 Google 登入」在取得用戶端註冊前被隱藏（請使用應用程式專用密碼），macOS / Linux 安裝套件較新。歡迎回報問題。

## 開發者

```text
src/Swiftlet.Domain          實體與儲存庫介面
src/Swiftlet.Application     命令 / 查詢 (Mediator)、同步服務、抽象
src/Swiftlet.Infrastructure  SQLite (EF Core)、MailKit、OAuth、金鑰鏈、背景工作
src/Swiftlet.Desktop         Avalonia 介面、檢視模型、在地化
```

```powershell
dotnet test --project tests/Swiftlet.Domain.Tests
dotnet test --project tests/Swiftlet.Application.Tests
dotnet test --project tests/Swiftlet.Infrastructure.Tests
dotnet test --project tests/Swiftlet.Desktop.Tests
```

[CLAUDE.md](CLAUDE.md) 詳細記錄了設計。如需使用獨立的資料目錄（例如截圖時），啟動前設定環境變數 `SWIFTLET_DATA_DIR`。

## 支援

問題與缺陷回報：[GitHub Issues](https://github.com/coldhighsun/Swiftlet/issues)。如果 Swiftlet 對你有幫助，歡迎點個 Star，讓更多人看到它。

## 授權條款

[MIT](LICENSE)。第三方元件見 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
