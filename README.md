<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/NetClip.App/Assets/netclip-logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="src/NetClip.App/Assets/netclip-logo.svg" />
  <img src="src/NetClip.App/Assets/netclip-logo.svg" alt="NetClip Logo" width="112" />
</picture>

# NetClip

**A local-first Windows clipboard manager for everyday productivity—instant history search, offline local storage, and optional LAN device sync.**

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyxlucky/netclip?color=0D9488&label=Release)](https://github.com/lyxlucky/netclip/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D6.svg)](https://github.com/lyxlucky/netclip/releases)

**English** &nbsp;|&nbsp; [简体中文](README.zh-CN.md)

[Screenshots](#screenshots) · [Key Features](#key-features) · [Installation & Updates](#installation--updates) · [Keyboard Shortcuts](#keyboard-shortcuts) · [Architecture & Benchmarks](#project-architecture) · [Development](#development-testing--packaging)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/workbench-dark-latex.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/workbench-light.png" />
  <img src="assets/screenshots/workbench-light.png" alt="NetClip Main Window Preview" width="960" />
</picture>

</div>

---

**NetClip** is a fast, local-first clipboard manager for Windows 10 and Windows 11. Every clip you copy—text, screenshots, web links, file lists, and math formulas—stays privately on your own computer for instant search, clear preview, and one-key paste. When you work across multiple PCs, you can also enable encrypted sync with paired LAN devices without creating a cloud account.

---

## Screenshots

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-light.png">
        <img src="assets/screenshots/workbench-light.png" alt="NetClip Main Window Light Theme" width="100%" />
      </a>
      <br />
      <strong>Main Window (Light Theme)</strong><br />
      <sub>Smart views, drag-and-drop custom groups, full clipboard history list, clear preview pane, and live LAN device status.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-dark-latex.png">
        <img src="assets/screenshots/workbench-dark-latex.png" alt="NetClip Dark Theme with Offline Math Formula Preview" width="100%" />
      </a>
      <br />
      <strong>Dark Theme &amp; Offline Math Formula Preview</strong><br />
      <sub>Renders math formulas crisply offline, adapts automatically to Light and Dark themes, and copies or saves high-resolution formula images in one click.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/quick-paste.png">
        <img src="assets/screenshots/quick-paste.png" alt="NetClip Quick Paste Window" width="100%" />
      </a>
      <br />
      <strong>Quick Paste at Cursor (<code>Ctrl + ~</code>)</strong><br />
      <sub>Summoned anywhere right beside your typing cursor, with <code>Ctrl+1..9</code> instant paste, quick filters, and live content preview.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/settings-center.png">
        <img src="assets/screenshots/settings-center.png" alt="NetClip Settings Center" width="100%" />
      </a>
      <br />
      <strong>Settings &amp; Auto-Categorization Rules</strong><br />
      <sub>Customize Dark, Light, or Follow System themes, window styles (Soft Transparency, Frosted Glass, Solid), shortcuts, web link previews, LAN device sync, and local history storage.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/tray-popover.png">
        <img src="assets/screenshots/tray-popover.png" alt="NetClip System Tray Quick Menu" width="100%" />
      </a>
      <br />
      <strong>System Tray Quick Menu</strong><br />
      <sub>One-click access to recent clips, plain-text paste, online LAN device count, clipboard recording toggle, and gentle update notifications.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/about-autoupdate.png">
        <img src="assets/screenshots/about-autoupdate.png" alt="NetClip About and In-App Auto-Update" width="100%" />
      </a>
      <br />
      <strong>About &amp; In-App Automatic Updates</strong><br />
      <sub>Checks for new versions, verifies installer integrity automatically, and updates and restarts NetClip in one click.</sub>
    </td>
  </tr>
</table>

---

## Key Features

### 1. Instant Quick Paste & Multi-Pane Main Window
- **Quick Paste (`Ctrl + ~`)**: Opens right beside your cursor in any Windows app—browsers, editors, Office apps, or chat tools—with multi-monitor scaling support. Press `Ctrl+1..9` to paste immediately, filter by type or pinned clips, and preview content before pasting.
- **Main Window (`Ctrl + Alt + V`)**: Browse smart categories and drag-and-drop custom groups on the left, scroll through your full clipboard history in the center, and view full content and details in the **Preview** pane on the right:
  - **Text & Code**: Clean syntax highlighting, plain-text paste, quick text cleanup, and side-by-side comparison between two clips. Power users can expand developer views (source, raw formats, and template tools) whenever needed.
  - **Images & Screenshots**: Smooth zoomable full-size image preview, precision color picker, and built-in **Image Text Extraction** (offline on Windows, plus optional high-accuracy cloud engines).
  - **Web Links**: Instant title and cover preview, automatic detection and one-click removal of tracking parameters, Markdown link copy, and built-in protection that skips private or sensitive links.
  - **Math Formulas**: Crisp, 100% offline math rendering with theme-adaptive ink, high-resolution image copy/save, and a split-pane live preview while editing.
  - **File Lists**: Automatic file-existence checking, quick folder reveal, path-format conversion, and one-click relocation when moved files are missing.

### 2. Everyday Organization & Paste Tools
- **Pinned & Never Auto-Delete**: Keep essential clips anchored at the top of your list, or mark clips as **Never Auto-Delete** so expiry and storage limits never remove them.
- **Quick Slots (1–9)**: Store frequently used text or links in numbered dedicated paste slots for one-key recall anytime.
- **Special Paste & Sequential Paste**: Strip formatting to plain text, remove blank lines, join into a single line, change letter case, clean web link tracking parameters, insert the current date/time, or queue multiple clips to paste in order. Advanced text transforms (code formatting, encoding, dynamic templates) remain neatly tucked inside a **Developer Tools** submenu.
- **Automatic Grouping Rules**: Organize everyday clips automatically into custom groups (such as **Saved Links**, **Daily Snippets**, and **Work Materials**).

### 3. Optional LAN Device Sync
- **No Cloud Account Needed**: Share text and image clips directly across your Windows PCs on the same local network.
- **Effortless Pairing**: Pick an automatically discovered **LAN Device** or paste a short pairing code to fill in connection details in one click.
- **Encrypted with Your Sync Password**: Every transfer is protected using your shared **Sync Password**, with per-device sync direction controls, on-demand **Test Connection**, and **Check Online Status**.

### 4. Privacy, Local History & Personalization
- **Local-First Storage**: All clipboard history, images, and preferences stay on your machine. Reclaim disk space anytime with **Clean Up Space**, back up and restore your history, or import existing clips from Ditto.
- **Clear Clipboard Recording Control**: Pause or resume **Clipboard Recording** in one click (clearly shown as **Recording** or **Paused**), and automatically skip sensitive clips from password managers such as 1Password, KeePassXC, and Bitwarden.
- **Tailored Look & Feel**: Choose **Dark**, **Light**, or **Follow System** themes, **Soft Transparency**, **Frosted Glass**, or **Solid** window styles, custom accent colors, and customizable fonts, sizes, and list density.

---

## Installation & Updates

Download the latest release from [**GitHub Releases**](https://github.com/lyxlucky/netclip/releases):

| Package | Best For | Update Experience |
| :--- | :--- | :--- |
| **`NetClip-Setup-win-x64.exe`** *(Recommended)* | Standard Windows installer. Installs for the current user by default with no administrator prompt required (optional all-users install is also available during setup). | **One-click in-app updates**: checks for updates automatically, verifies package integrity before installation, and upgrades and relaunches NetClip smoothly. |
| **`NetClip-win-x64-self-contained.zip`** | Portable ready-to-run package with everything included (no installation required). | Notifies you when a newer version is available and opens the release download page. |
| **`NetClip-win-x64-net10.zip`** | Smaller portable package (~37 MB) for PCs that already have the .NET 10 runtime installed. | Notifies you when a newer version is available and opens the release download page. |

> **Portable Storage**: If you prefer storing all local history and settings directly inside the NetClip program folder, see the collapsible note under [Technical Specifications](#performance-benchmarks--technical-specifications) below.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + ~` / `Alt + V` | Open Quick Paste anywhere *(customizable in Settings)* |
| `Ctrl + Alt + V` | Open the Main Window |
| `Ctrl + 1` – `Ctrl + 9` | Immediately paste one of the top 9 clips |
| `Enter` / `Shift + Enter` | Paste immediately / Paste as plain text |
| `Space` | Open full-size image preview & extract text |
| `Ctrl + F` | Focus search bar to filter by content, source app, or type |
| `Ctrl + E` / `Ctrl + P` | Edit clip / Pin or unpin clip |
| `Ctrl + M` / `Ctrl + Z` | Merge-paste selected clips / Undo delete within 5 seconds |
| `Ctrl + ,` / `Esc` | Open Settings / Clear search or close window |

---

## Project Architecture

*The sections below are intended for open-source contributors, security reviewers, and developers building from source.*

```text
netclip/
├── Directory.Build.props                # Unified .NET 10 / Nullable / deterministic build settings
├── Directory.Packages.props             # Central Package Management (CPM) version locks
├── coverlet.runsettings                 # Coverlet code coverage filtering rules
├── NetClip.sln
├── assets/
│   └── screenshots/                     # Rendered UI screenshots for documentation
├── installer/
│   ├── NetClip.iss                      # Inno Setup 6 script (per-user default, in-app update, EN/ZH-CN)
│   └── Languages/ChineseSimplified.isl  # Simplified Chinese Inno Setup 6 language overlay
├── scripts/
│   ├── build-installer.ps1              # Self-contained Inno Setup installer + SHA256SUMS.txt builder
│   └── test.ps1                         # Layered test runner + Coverlet/ReportGenerator coverage gates
├── src/
│   ├── NetClip.Core/                    # Domain models, plain-language mappers/formatters, parsers, templates, Diff
│   ├── NetClip.Infrastructure/          # SQLite WAL/FTS5 persistence, URL preview cache, LAN sync, backup, Never-Log
│   ├── NetClip.Platform.Windows/        # Win32 clipboard gateway, WinRT OCR, MSAA caret tracking, DPAPI, hotkeys
│   └── NetClip.App/                     # Avalonia 12 multi-window desktop UI, Skia formula renderer & caches
├── tests/
│   ├── NetClip.TestKit/                 # Shared test harness (Workspace Fixture, NSubstitute, FakeTimeProvider, Bogus)
│   ├── NetClip.Tests/                   # xUnit v3 unit, integration, concurrency, CsCheck fuzzing & Verify snapshots
│   ├── NetClip.Tests.Ui/                # Avalonia 12 Headless + Skia rendering, drag-drop & keyboard UI tests
│   └── NetClip.Tests.Architecture/      # NetArchTest layering, Never-Log & engineering guardrail tests
└── benchmarks/
    └── NetClip.Benchmarks/              # BenchmarkDotNet hot-path latency & allocation benchmarks
```

---

## Performance Benchmarks & Technical Specifications

<details>
<summary><strong>Performance Benchmarks</strong> (Intel Core i5-12600KF, Windows 11 x64, .NET 10 Release, 10,000-entry SQLite WAL/FTS5)</summary>

<br />

| Workload / Metric | Measured Result | Notes |
| :--- | ---: | :--- |
| **Streaming SHA-256 (~456 KB text)** | **215.6 μs** | **393 B** managed allocation (0 Gen0 / zero LOH) |
| **10,000-Row SQLite Timeline Page 1** (`Limit=100`) | **0.45 ms P50** | 0.80 ms P95 — well under a 16.6 ms UI frame |
| **10,000-Row Chinese Trigram FTS5 Search** | **3.80 ms P50** | 12-thread concurrent R/W: **0 `SQLITE_BUSY` errors** |
| **10,000-Row `GetStatsAsync()`** | **2.31 ms Mean** | **2.59 ms P99** via covering index + in-flight coalescing |
| **LAN 3.0 AES-256-GCM (1 MB PNG payload)** | **2,717 MB/s** | Hardware AES-NI; PBKDF2 O(1) cache hit: **~1 μs** |
| **Offline Skia LaTeX Render (2x DPI, warm)** | **1.81 – 9.81 ms** | Inline `$E=mc^2$` to complex integrals + LRU cache |
| **Tray-Minimized Startup (`--minimized`, 5k DB)** | **746.8 ms** | Warm launch with lazy window/VM initialization |
| **Idle Tray Resident Memory (`--minimized`, 5k DB)** | **62.7 MB Private** | 121.6 MB Working Set (self-contained single-file) |

</details>

<details>
<summary><strong>Security, Encryption, Protocol &amp; Storage Technical Details</strong></summary>

<br />

- **LAN Sync 3.0 Protocol**: Ephemeral NIST P-256 ECDHE-PSK forward-secret handshake (`NC3H` ≤ 4 KB pre-auth frame cap) + `AES-256-GCM` + `PBKDF2-SHA256` (600,000 iterations) with per-frame 128-bit HKDF salt and 96-bit nonce, directional session keys (`C2S`/`S2C`), timestamp-window + nonce deduplication replay defense, binary zero-Base64 framing (`NC3B` / `NC3P`), multi-NIC directed subnet UDP discovery, and Windows DPAPI secret storage at rest.
- **Native Win32 Clipboard & Caret Integration**: Atomic Win32 clipboard capture honoring `ExcludeClipboardContentFromMonitorProcessing` and `CanUploadToCloudClipboard`, zero-overhead self-write suppression via `GetClipboardSequenceNumber()`, lossless PNG / Office rich format preservation, UIPI elevated-window detection, and `GetGUIThreadInfo` + MSAA `OBJID_CARET` cursor tracking (`PerMonitorV2` DPI aware).
- **Web Link Preview Safety**: Offline structured parsing + on-demand stateless cookie-free streaming (256 KB cap stopping at `</head>`) with 8-layer SSRF, DNS rebinding, private IP, sensitive parameter, SVG, and pixel-bomb defenses; thumbnails re-encoded via Skia.
- **Offline Math & OCR**: Offline formula rendering via `CSharpMath.Rendering` + `SkiaSharp 3` + embedded Latin Modern Math font (1x/2x/3x PNG & `CF_DIB`); offline OCR via Windows WinRT `Windows.Media.Ocr` plus optional cloud engines.
- **Persistence & Never-Log Policy**: SQLite WAL + FTS5 trigram full-text index, isolated `url_previews` TTL/LRU cache table, Zip Slip / Zip Bomb protected `.ncbak` archives, and architecture-enforced Never-Log redaction of clipboard text, LaTeX source, URL paths/queries, and page titles.
- **Portable Flag & Release Checksum Verification**: Place an empty `portable.flag` file beside `NetClip.exe` to store all data in the executable folder. Every release includes `SHA256SUMS.txt` (verify in PowerShell via `Get-FileHash NetClip-Setup-win-x64.exe -Algorithm SHA256`), and in-app auto-updates enforce HTTPS GitHub host/redirect allowlists, mandatory SHA-256 digest checks, and PE header validation.

</details>

---

## Development, Testing & Packaging

### Prerequisites
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 10 (1809+) / Windows 11 (x64)
- *(Optional for installer builds)* [Inno Setup 6](https://jrsoftware.org/isdl.php) — install via `winget install --id JRSoftware.InnoSetup -e`

### Build & Test

```powershell
# Release build (warnings treated as errors)
dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true

# Run full layered test suite (xUnit v3, Avalonia Headless Skia UI, fuzzing, snapshot & architecture tests)
dotnet test NetClip.sln --configuration Release --no-build --verbosity normal

# Run full test suite + Coverlet/ReportGenerator coverage report + CI gates (Overall >= 70%, Core >= 85%)
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Configuration Release -Coverage -MinLineCoverage 70 -MinCoreCoverage 85

# Run locally
dotnet run --project src/NetClip.App/NetClip.App.csproj -c Release
```

### Single-File Publishing

```powershell
# Framework-dependent single-file (~37 MB, requires .NET 10 runtime)
dotnet publish src/NetClip.App/NetClip.App.csproj -c Release -r win-x64 `
  --self-contained false `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/win-x64

# Self-contained single-file (no .NET runtime required on target machine)
dotnet publish src/NetClip.App/NetClip.App.csproj -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/win-x64-standalone
```

### Build Windows Installer (Inno Setup 6)

```powershell
# Builds dist/NetClip-Setup-win-x64.exe (self-contained) and dist/SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1 -Version 1.0.0
```

- Pushing a `v*` Git tag triggers [`.github/workflows/release.yml`](.github/workflows/release.yml) to automatically test, compile, and publish `NetClip-Setup-win-x64.exe`, both portable `.zip` packages, and `SHA256SUMS.txt`.

---

## Local Data Storage

All clipboard history, configuration, images, and caches stay strictly on your machine (and can be migrated live from Settings):

- **History Database**: `%LocalAppData%\NetClip\netclip.db`
- **Saved Images**: `%LocalAppData%\NetClip\images\`
- **Web Link Preview Cache**: `%LocalAppData%\NetClip\cache\url_previews\` *(configurable quota & retention)*
- **Diagnostic Logs (Never-Log Redacted)**: `%LocalAppData%\NetClip\logs\`

---

## License

NetClip is open-source software licensed under the [MIT License](LICENSE).

<div align="center">
<sub>Read in another language: <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a></sub>
</div>
