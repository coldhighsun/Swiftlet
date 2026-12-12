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

[English](README.md) | 简体中文 | [繁體中文](README.zh-TW.md)

</div>

---

基于 [.NET 11](https://dotnet.microsoft.com/) 与 [Avalonia 12](https://avaloniaui.net/) 打造的跨平台桌面邮件客户端：快速、注重隐私。  
把所有 IMAP/SMTP 邮箱汇集到一个统一收件箱，瞬间搜索多年的邮件，并且所有数据都加密保存在你自己的电脑上。  
**可选的 AI 功能**可以帮你摘要、翻译、写信和给邮件打标签，既可以用云端服务，也可以用运行在你自己电脑上的模型。

## ✨ AI 由你做主

Swiftlet 可以让 AI 模型帮你处理邮件。添加服务之前它一直处于关闭状态，并且可以完全在你自己的电脑上运行。

| | 能做什么 |
|---|---|
| 📝 **摘要** | 用你选择的语言概括长邮件的要点。 |
| 🌐 **翻译** | HTML 邮件保留原有排版、链接和样式。译文会保存下来（与邮件一起加密），下次打开这封邮件时直接显示。 |
| ✍️ **写作辅助** | 润色、改为正式 / 简洁 / 友好语气、校对、译成英文或中文，或根据你的要点起草回复。替换原文前先给你预览。 |
| 🏷️ **分类** | 建议标签以及"需要回复""有截止日期"等状态标记，也可以开启新邮件自动打标签。 |

- **模型任选**：Claude API，或任意 OpenAI 兼容服务，包括 Ollama、LM Studio 等本地服务。
- **按功能分配模型**：可以添加多个服务，为每个功能单独指定，例如翻译用小巧的翻译模型，其余用通用模型。未指定服务的功能保持关闭。
- **主动权在你**：除了需要手动开启的自动分类之外，只有你发起 AI 操作时邮件内容才会发给服务。附件永远不会发送，API Key 保存在系统钥匙串中。

<p align="center">
  <a href="docs/screenshots/zh-light-ai.png"><img src="docs/screenshots/zh-light-ai.png" width="440" alt="AI 设置：两个本地模型，每个功能指定使用哪一个"></a>
  <a href="docs/screenshots/zh-light-ai-service.png"><img src="docs/screenshots/zh-light-ai-service.png" width="318" alt="编辑本地 AI 服务"></a>
  <br>
  <em>两个本地模型各司其职：一个负责翻译，另一个负责其余功能</em>
</p>

## 截图

> 所有截图均使用虚构的演示账户和邮件。点击图片可查看大图。

| 浅色 | 深色 |
|:---:|:---:|
| [![统一收件箱与 HTML 邮件](docs/screenshots/zh-light-newsletter.png)](docs/screenshots/zh-light-newsletter.png) | [![深色主题，HTML 邮件同样转换](docs/screenshots/zh-dark-newsletter.png)](docs/screenshots/zh-dark-newsletter.png) |
| **统一收件箱、标签与精美 HTML 邮件** | **深色邮件视图：正文跟随主题** |
| [![带图表的 HTML 周报](docs/screenshots/zh-light-report.png)](docs/screenshots/zh-light-report.png) | [![深色主题下的周报](docs/screenshots/zh-dark-report.png)](docs/screenshots/zh-dark-report.png) |
| **混合列表中的账户颜色标记与标签** | **深色下排版与图表依然清晰** |
| [![搜索条件面板](docs/screenshots/zh-light-filter.png)](docs/screenshots/zh-light-filter.png) | [![带附件的订单邮件](docs/screenshots/zh-light-order.png)](docs/screenshots/zh-light-order.png) |
| **带筛选条件的全文搜索** | **附件卡片位于正文下方** |
| [![设置](docs/screenshots/zh-light-settings.png)](docs/screenshots/zh-light-settings.png) | [![写邮件窗口](docs/screenshots/zh-light-compose.png)](docs/screenshots/zh-light-compose.png) |
| **设置：语言、主题、六套配色** | **写邮件窗口：纯文本与 HTML 格式** |
| [![标签页](docs/screenshots/zh-dark-labels.png)](docs/screenshots/zh-dark-labels.png) | [![森林配色（深色）](docs/screenshots/zh-dark-forest.png)](docs/screenshots/zh-dark-forest.png) |
| **标签页：每个标签的邮件统计** | **每套配色都有浅色与深色（森林，深色）** |

## 功能特色

**所有邮箱，一个收件箱**
- 支持任意数量的 IMAP/SMTP 账户：Gmail、Outlook / Microsoft 365、iCloud、QQ、163 等，内置服务商预设。
- 跨账户统一收件箱、账户颜色标记、拖拽调整账户顺序，以及可跨账户使用的本地标签。
- 归档、在文件夹间移动、多选删除、"全部标为已读"，操作先在本地生效，再在后台写回服务器。

**又快又实时**
- 收件箱使用 IMAP IDLE 推送，增量同步，每个账户并行多个连接。
- 后台按从新到旧的顺序下载完整历史邮件，不影响新邮件到达。
- 已读、星标状态立即双向同步。

**真正找得到的搜索**
- 基于 SQLite FTS5 的全文索引，可按发件人 / 收件人、主题、日期范围、附件、未读、星标筛选。
- 在任意地址上选择"显示邮件"，即可看到与此人的全部往来。

**默认注重隐私与安全**
- 本地数据库全部加密（ChaCha20-Poly1305），密钥保存在系统钥匙串（Windows DPAPI、macOS 钥匙串、Linux Secret Service）。
- HTML 邮件不会执行脚本；远程图片默认拦截，可按邮件、发件人或域名放行。
- 支持 OAuth 2.0 + PKCE（代码中不内置密钥）或应用专用密码。没有中转服务器：Swiftlet 直接连接你的邮件服务器。

**舒适地阅读**
- HTML 邮件渲染，深色模式跟随主题，支持内嵌图片，并能正确识别 GBK / Big5 / Windows 代码页等编码。
- 鼠标悬停预览附件（图片、文本、zip、docx / xlsx / pptx），安全地打开和保存。
- 通讯录支持 vCard / CSV 导入导出，写信时自动补全收件人。

**像原生应用一样顺手**
- 托盘图标带未读提示，新邮件弹窗支持快捷操作，可选开机自启与隐藏启动。
- 简体中文、繁体中文和英文界面，浅色 / 深色 / 跟随系统，六套配色。
- 自动检查更新，Windows 安装包经校验和验证。

## 安装

从 [Releases](https://github.com/coldhighsun/Swiftlet/releases/latest) 页面下载适合你系统的安装包。

| 平台 | 安装包 | 说明 |
|---|---|---|
| Windows | `Swiftlet-Setup-vX.Y.Z.exe` | 当前用户安装，无需管理员权限，可自动更新 |
| Windows | `Swiftlet-vX.Y.Z-win-x64-portable.zip` | 自包含，解压即用 |
| Windows | `...-portable-framework-dependent.zip` | 体积更小，需要安装 .NET 11 x64 运行时 |
| Linux | `Swiftlet-vX.Y.Z-linux-x64.tar.gz` | 自包含，需要系统提供 ICU 和 WebKitGTK |
| macOS | `Swiftlet-vX.Y.Z-osx-arm64.dmg` | Apple 芯片，macOS 15 及以上。仅临时签名：首次需在"系统设置 → 隐私与安全性"中允许 |

可用同一发布页的 `SHA256SUMS.txt` 校验下载文件。Windows 安装程序暂未代码签名，SmartScreen 可能会给出提示。

### 运行环境

- Windows 需要 Microsoft Edge WebView2 运行时来显示 HTML 邮件（Windows 11 已自带）。
- Linux 需要 WebKitGTK；macOS 使用系统自带的 WebKit。

### 从源码构建运行

需要 [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0)（版本已固定在 `global.json`）和 git。必须完整克隆，因为版本号来自 git 标签。

```powershell
git clone https://github.com/coldhighsun/Swiftlet.git
cd Swiftlet
dotnet build Swiftlet.slnx
dotnet run --project src/Swiftlet.Desktop
```

## 快速上手

1. 启动 Swiftlet，点击**添加账号**。
2. 选择服务商，或手动填写 IMAP/SMTP 服务器。Microsoft 账户可通过浏览器登录；Gmail 和 iCloud 请先创建**应用专用密码**（对话框中有对应页面的链接）。
3. Swiftlet 先同步最新邮件，再在后台继续下载更早的邮件。
4. 点击搜索框旁的筛选按钮进行高级搜索，右键账户进入账户设置，点击齿轮图标打开设置，调整语言、主题、AI 与隐私选项。

## 隐私

邮件、联系人和设置都保存在你的电脑上。Swiftlet 只会连接你配置的邮件服务器；如果你启用，还会访问 GitHub 检查更新，以及你自己选择的 AI 服务。详见 [PRIVACY.md](PRIVACY.md) 与 [TERMS.md](TERMS.md)。

## 项目状态与已知限制

Swiftlet 仍处于早期版本。大部分功能有自动化测试覆盖，但并非每个服务商和平台都在真实服务器和桌面上验证过，其中 Windows 与 Gmail 使用最多。已知不足：暂不同步草稿，"使用 Google 登录"在取得客户端注册前被隐藏（请使用应用专用密码），macOS / Linux 安装包较新。欢迎反馈问题。

## 开发者

```text
src/Swiftlet.Domain          实体与仓储接口
src/Swiftlet.Application     命令 / 查询 (Mediator)、同步服务、抽象
src/Swiftlet.Infrastructure  SQLite (EF Core)、MailKit、OAuth、钥匙串、后台任务
src/Swiftlet.Desktop         Avalonia 界面、视图模型、本地化
```

```powershell
dotnet test --project tests/Swiftlet.Domain.Tests
dotnet test --project tests/Swiftlet.Application.Tests
dotnet test --project tests/Swiftlet.Infrastructure.Tests
dotnet test --project tests/Swiftlet.Desktop.Tests
```

[CLAUDE.md](CLAUDE.md) 详细记录了设计。如需使用独立的数据目录（例如截图时），启动前设置环境变量 `SWIFTLET_DATA_DIR`。

## 支持

问题与缺陷反馈：[GitHub Issues](https://github.com/coldhighsun/Swiftlet/issues)。如果 Swiftlet 对你有帮助，欢迎点个 Star，让更多人看到它。

## 许可证

[MIT](LICENSE)。第三方组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
