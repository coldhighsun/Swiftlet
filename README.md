<p align="center">
  <img src="docs/icon.png" alt="Swiftlet" width="128">
</p>

<h1 align="center">Swiftlet</h1>

<p align="center">
  <a href="https://github.com/coldhighsun/Swiftlet/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/coldhighsun/Swiftlet/ci.yml?branch=main&label=CI" alt="CI"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/releases/latest"><img src="https://img.shields.io/github/v/release/coldhighsun/Swiftlet?label=release" alt="Latest release"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/releases"><img src="https://img.shields.io/github/v/release/coldhighsun/Swiftlet?include_prereleases&label=pre-release" alt="Pre-release"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/releases"><img src="https://img.shields.io/github/downloads/coldhighsun/Swiftlet/total" alt="Downloads"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/issues"><img src="https://img.shields.io/github/issues/coldhighsun/Swiftlet" alt="Issues"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/commits/main"><img src="https://img.shields.io/github/last-commit/coldhighsun/Swiftlet" alt="Last commit"></a>
  <a href="https://github.com/coldhighsun/Swiftlet/stargazers"><img src="https://img.shields.io/github/stars/coldhighsun/Swiftlet?style=flat" alt="Stars"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License: MIT"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-11-512BD4" alt=".NET 11"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey" alt="Platforms">
</p>

<p align="center">English | <a href="README.zh-CN.md">简体中文</a></p>

<p align="center">
A fast, private, cross-platform desktop mail client built on <a href="https://dotnet.microsoft.com/">.NET 11</a> and <a href="https://avaloniaui.net/">Avalonia 12</a>.<br>
Bring all your IMAP/SMTP accounts into one unified inbox, search years of mail instantly, and keep every byte of it encrypted on your own machine.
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
| [![Settings](docs/screenshots/en-light-settings.png)](docs/screenshots/en-light-settings.png) | |
| **Settings: language, theme, six color schemes** | |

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

**Optional AI helpers** (off by default, your own key or a local model)
- Summarize and translate a message, polish or draft replies, and suggest labels and priorities. Nothing is sent or changed without your click.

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

Swiftlet is an early release. Most of it is covered by automated tests, but not every provider and platform has been tried against real servers and desktops yet; Windows and Gmail have seen the most use. Known gaps: no draft sync, no CONDSTORE flag sync for very large folders, "Sign in with Google" is hidden until a client registration is available (use an app password), and macOS / Linux packages are new. Bug reports are very welcome.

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
