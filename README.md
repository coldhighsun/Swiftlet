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

English | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md)

</div>

---

A fast, private, cross-platform desktop mail client built on [.NET 11](https://dotnet.microsoft.com/) and [Avalonia 12](https://avaloniaui.net/).  
Bring all your IMAP/SMTP accounts into one unified inbox, search years of mail instantly, and keep every byte of it encrypted on your own machine.  
**Optional AI** summarizes, translates, helps you write and labels your mail, with a cloud service or with a model running on your own computer.

## ✨ AI, on your terms

Swiftlet can put an AI model to work on your mail. It is off until you add a service, and it can run entirely on your own computer.

| | What it does |
|---|---|
| 📝 **Summarize** | The gist of a long message, in the language you choose. |
| 🌐 **Translate** | HTML mail keeps its layout, links and styles. Translations are saved (encrypted with your mail) and shown again the next time you open the message. |
| ✍️ **Writing help** | Polish, make formal, concise or friendly, proofread, translate to English or Chinese, or draft a reply from your notes. You preview the result before it replaces anything. |
| 🏷️ **Classify** | Suggests labels and flags such as "Needs Reply" or "Has Deadline". Optionally label new mail automatically. |

- **Bring your own model**: the Claude API, or any OpenAI-compatible service, including local ones such as Ollama and LM Studio.
- **One model per job**: add several services and pick one for each feature, for example a small translation model for translating and a general model for the rest. A feature without a service stays off.
- **You stay in control**: apart from automatic classification, which you have to switch on, mail is sent to a service only when you ask for an AI action. Attachments are never sent, and API keys are kept in your system keychain.

<p align="center">
  <a href="docs/screenshots/en-light-ai.png"><img src="docs/screenshots/en-light-ai.png" width="440" alt="AI settings with two local models and a model chosen for each feature"></a>
  <a href="docs/screenshots/en-light-ai-service.png"><img src="docs/screenshots/en-light-ai-service.png" width="318" alt="Editing a local AI service"></a>
  <br>
  <em>Two local models side by side: one for translation, one for everything else</em>
</p>

## Screenshots

> Every screenshot uses made-up demo accounts and messages. Click an image to view it full size.

| Light | Dark |
|:---:|:---:|
| [![Unified inbox with an HTML newsletter](docs/screenshots/en-light-newsletter.png)](docs/screenshots/en-light-newsletter.png) | [![The same view in the dark theme; the HTML mail is converted too](docs/screenshots/en-dark-newsletter.png)](docs/screenshots/en-dark-newsletter.png) |
| **Unified inbox, labels and rich HTML mail** | **Dark mail view: the message follows the theme** |
| [![HTML report with charts](docs/screenshots/en-light-report.png)](docs/screenshots/en-light-report.png) | [![Report in the dark theme](docs/screenshots/en-dark-report.png)](docs/screenshots/en-dark-report.png) |
| **Colored account marks and labels in mixed lists** | **Layouts and charts stay readable in dark** |
| [![Search conditions panel](docs/screenshots/en-light-filter.png)](docs/screenshots/en-light-filter.png) | [![Order mail with an attachment](docs/screenshots/en-light-order.png)](docs/screenshots/en-light-order.png) |
| **Full-text search with filters** | **Attachment cards below the message** |
| [![Settings](docs/screenshots/en-light-settings.png)](docs/screenshots/en-light-settings.png) | [![Compose window](docs/screenshots/en-light-compose.png)](docs/screenshots/en-light-compose.png) |
| **Settings: language, theme, six color schemes** | **Compose window with plain text and HTML formatting** |
| [![Labels page](docs/screenshots/en-light-labels.png)](docs/screenshots/en-light-labels.png) | [![Forest color scheme in the dark theme](docs/screenshots/en-dark-forest.png)](docs/screenshots/en-dark-forest.png) |
| **Labels page: counts per label** | **Every color scheme has a light and a dark variant (Forest, dark)** |

## Features

**One inbox for everything**
- Any number of IMAP/SMTP accounts: Gmail, Outlook / Microsoft 365, iCloud, QQ, 163 and other providers, with provider presets.
- A unified inbox across accounts, colored account marks, drag-to-reorder accounts, and local labels that work across accounts.
- Archive, move between folders, multi-select delete and "mark folder as read", all queued locally and written to the server in the background.

**Fast and always current**
- IMAP IDLE push for the inbox, incremental sync, parallel connections per account.
- Downloads your full history in the background (newest first), without blocking new mail.
- Read and starred state syncs both ways right away.

**Search that finds things**
- SQLite FTS5 full-text index with filters for sender / recipient, subject, date range, attachments, unread and starred.
- "Show messages" on any address brings up everything you exchanged with that person.

**Privacy and security by default**
- All local databases are encrypted (ChaCha20-Poly1305); the key lives in your system keychain (Windows DPAPI, macOS Keychain, Linux Secret Service).
- HTML mail never runs scripts. Remote images are blocked until you allow them, per message, sender or domain.
- OAuth 2.0 with PKCE (no embedded secrets) or app passwords. There is no relay service in between: Swiftlet talks to your mail server directly.

**Made to read**
- HTML mail rendering with a dark mode that follows your theme, inline images, and charset detection that copes with GBK / Big5 / Windows code pages.
- Attachment preview on hover (images, text, zip, docx / xlsx / pptx), safe open and save.
- A contacts book with vCard / CSV import and export, and recipient suggestions.

**Feels like a native app**
- Tray icon with an unread indicator, new-mail pop-up with quick actions, optional start at sign-in and hidden start.
- English, Simplified Chinese and Traditional Chinese UI, light / dark / system themes, six color schemes.
- Automatic update checks with checksum-verified installers on Windows.

## Installation

Download the package for your system from the [Releases](https://github.com/coldhighsun/Swiftlet/releases/latest) page.

| Platform | Package | Notes |
|---|---|---|
| Windows | `Swiftlet-Setup-vX.Y.Z.exe` | Per-user installer, no admin rights needed; updates itself |
| Windows | `Swiftlet-vX.Y.Z-win-x64-portable.zip` | Self-contained, just unzip and run |
| Windows | `...-portable-framework-dependent.zip` | Smaller; needs the .NET 11 x64 runtime |
| Linux | `Swiftlet-vX.Y.Z-linux-x64.tar.gz` | Self-contained; needs ICU and WebKitGTK |
| macOS | `Swiftlet-vX.Y.Z-osx-arm64.dmg` | Apple silicon, macOS 15+. Ad-hoc signed: allow it once in System Settings, Privacy & Security |

Verify downloads with `SHA256SUMS.txt` from the same release. The Windows installer is not code signed yet, so SmartScreen may show a warning.

### Requirements

- Windows needs the Microsoft Edge WebView2 runtime (already present on Windows 11) to display HTML mail.
- Linux needs WebKitGTK; macOS uses the built-in WebKit.

### Build and run from source

You need the [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0) (the version is pinned in `global.json`) and git. A full clone is required because the version number comes from git tags.

```powershell
git clone https://github.com/coldhighsun/Swiftlet.git
cd Swiftlet
dotnet build Swiftlet.slnx
dotnet run --project src/Swiftlet.Desktop
```

## Getting started

1. Start Swiftlet and click **Add account**.
2. Pick a provider, or enter your IMAP/SMTP servers. Microsoft accounts can sign in with the browser; for Gmail and iCloud create an **app-specific password** (the dialog links to the right page).
3. Swiftlet syncs the newest mail first and keeps downloading older mail in the background.
4. Press the filter button next to the search box for advanced search, right-click an account for settings, and open Settings (gear icon) for language, theme, AI and privacy options.

## Privacy

Your mail, contacts and settings stay on your computer. Swiftlet connects only to the mail servers you configure, and, if you enable them, the update check on GitHub and the AI service you choose. See [PRIVACY.md](PRIVACY.md) and [TERMS.md](TERMS.md).

## Project status and known limits

Swiftlet is an early release. Most of it is covered by automated tests, but not every provider and platform has been tried against real servers and desktops yet; Windows and Gmail have seen the most use. Known gaps: no draft sync, "Sign in with Google" is hidden until a client registration is available (use an app password), and macOS / Linux packages are new. Bug reports are very welcome.

## For developers

```text
src/Swiftlet.Domain          entities and repository interfaces
src/Swiftlet.Application     commands / queries (Mediator), sync services, abstractions
src/Swiftlet.Infrastructure  SQLite (EF Core), MailKit, OAuth, keychain, background workers
src/Swiftlet.Desktop         Avalonia UI, view models, localization
```

```powershell
dotnet test --project tests/Swiftlet.Domain.Tests
dotnet test --project tests/Swiftlet.Application.Tests
dotnet test --project tests/Swiftlet.Infrastructure.Tests
dotnet test --project tests/Swiftlet.Desktop.Tests
```

[CLAUDE.md](CLAUDE.md) documents the design in depth. To use a separate data directory (for example for screenshots) set the environment variable `SWIFTLET_DATA_DIR` before starting the app.

## Support

Questions and bug reports: [GitHub Issues](https://github.com/coldhighsun/Swiftlet/issues). If Swiftlet is useful to you, a star helps others find it.

## License

[MIT](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
