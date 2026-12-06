<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/NetClip.App/Assets/netclip-logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="src/NetClip.App/Assets/netclip-logo.svg" />
  <img src="src/NetClip.App/Assets/netclip-logo.svg" alt="NetClip Logo" width="112" />
</picture>

# NetClip

**A local-first, keyboard-driven, end-to-end encrypted clipboard workbench built for Windows 10/11 developers.**

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyxlucky/netclip?color=0D9488&label=Release)](https://github.com/lyxlucky/netclip/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia 12](https://img.shields.io/badge/Avalonia-12.1-0D9488.svg)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D6.svg)](https://github.com/lyxlucky/netclip/releases)

**English** &nbsp;|&nbsp; [简体中文](README.zh-CN.md)

[Screenshots](#screenshots) · [Key Features](#key-features) · [Installation & Auto-Update](#installation--auto-update) · [Benchmarks](#performance-benchmarks) · [Shortcuts](#keyboard-shortcuts) · [Development](#development-testing--packaging)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/workbench-dark-latex.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/workbench-light.png" />
  <img src="assets/screenshots/workbench-light.png" alt="NetClip Workbench Preview" width="960" />
</picture>

</div>

---

**NetClip** is a high-performance Windows desktop clipboard manager and developer workbench powered by **Avalonia 12**, **.NET 10**, and **SQLite WAL/FTS5**. Designed around zero-cloud privacy, instant keyboard workflows, rich multimodal inspectors (code, offline LaTeX math, privacy-first URLs, screenshots with offline WinRT OCR, file lists), and **ECDHE-PSK + AES-256-GCM** encrypted LAN synchronization.

---

## Screenshots

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-light.png">
        <img src="assets/screenshots/workbench-light.png" alt="NetClip Workbench Light Fluent Theme" width="100%" />
      </a>
      <br />
      <strong>Three-Column Workbench (Light Fluent)</strong><br />
      <sub>Smart views, drag-and-drop custom groups, infinite timeline, zero-dependency syntax highlighting, Hex/Raw format inspector, and live LAN peer indicator.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-dark-latex.png">
        <img src="assets/screenshots/workbench-dark-latex.png" alt="NetClip Dark Workbench with Offline Skia LaTeX Rendering" width="100%" />
      </a>
      <br />
      <strong>Dark Mode & Offline LaTeX Math Inspector</strong><br />
      <sub>100% offline math rendering via <code>CSharpMath.Rendering</code> + <code>SkiaSharp 3</code> + embedded Latin Modern Math font, with theme-adaptive foreground and 1x/2x/3x PNG / <code>CF_DIB</code> export.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/quick-paste.png">
        <img src="assets/screenshots/quick-paste.png" alt="NetClip Quick Paste Popup" width="100%" />
      </a>
      <br />
      <strong>Caret-Following Quick Paste (<code>Ctrl + ~</code>)</strong><br />
      <sub>Global hotkey popup with Win32 + MSAA caret tracking, <code>Ctrl+1..9</code> instant paste, regex/semantic chips, and live bottom content preview.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/settings-center.png">
        <img src="assets/screenshots/settings-center.png" alt="NetClip 6-Tab Settings Center" width="100%" />
      </a>
      <br />
      <strong>6-Tab Settings & Auto-Rules Center</strong><br />
      <sub>Configure Light/Dark/System themes, backdrop materials, surface opacity, accent colors, global shortcut recording, URL preview policy, LAN encryption, and live storage migration.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/tray-popover.png">
        <img src="assets/screenshots/tray-popover.png" alt="NetClip Dynamic System Tray Popover" width="100%" />
      </a>
      <br />
      <strong>Dynamic System Tray Popover</strong><br />
      <sub>One-click recent clips, plain-text paste, live LAN online count, quick actions, and a non-intrusive update badge when a newer GitHub release is available.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/about-autoupdate.png">
        <img src="assets/screenshots/about-autoupdate.png" alt="NetClip About Dialog and Verified In-App Auto-Update" width="100%" />
      </a>
      <br />
      <strong>About & Verified In-App Auto-Update</strong><br />
      <sub>Built-in release checker with HTTPS GitHub host allowlisting, mandatory SHA-256 verification, PE header validation, and silent Inno Setup upgrade handoff.</sub>
    </td>
  </tr>
</table>

---

## Key Features

### 1. Windows 11 Fluent v2 Multi-Window Workflow
- **Quick Paste Popup (`QuickPaste`)**: Summoned via global hotkey with precision caret-following powered by **Win32 `GetGUIThreadInfo` + MSAA `OBJID_CARET`** (works across VS Code, Chrome, Edge, Electron apps, Office, and terminals), multi-monitor `PerMonitorV2` DPI support, and coordinate memory. Supports `Ctrl+1..9` instant paste, regex/case/pinned filters, and instant previews.
- **Three-Column Desktop Workbench (`Workbench`)**: Smart categories and drag-and-drop custom groups on the left, virtualized infinite-scroll clip timeline in the center, and a multimodal inspector on the right:
  - **Code / JSON / SQL / CLI Inspector**: Zero-dependency syntax highlighting, line numbers, Hex dump, raw clipboard format viewer, one-click minify/escape/template expansion, and **side-by-side Unified Diff**.
  - **Offline LaTeX Math Inspector & Live Editor**: Built on **`CSharpMath.Rendering` + `SkiaSharp 3` + embedded Latin Modern Math font** for 100% offline crisp rendering of standalone equations (`$...$`, `$$...$$`, `\[...\]`, `\(...\)`, `\begin{align}...\end{align}`, and high-confidence bare formulas) as well as mixed-prose math. Features Light/Dark adaptive ink, 1x/2x/3x PNG / `CF_DIB` copy & save, and a 250 ms debounced split-pane live formula editor in `ClipEditorDialog`.
  - **Privacy-First Dual-Layer URL Previewer**:
    - **L1 Offline Structured Breakdown** (zero network requests): Instant host/path/query parsing, IDN homograph warning, automatic masking of sensitive query tokens, and one-click clean URL / Markdown link copy with tracking parameters stripped.
    - **L2 On-Demand Safe Rich Preview**: 250 ms selection debounce, 6-state machine, 8-layer defense against SSRF, DNS rebinding, private IPs, sensitive query parameters, SVG exploits, and pixel bombs; stateless cookie-free streaming up to 256 KB stopping at `</head>`, with Skia re-encoded safe thumbnail cache.
  - **PNG Screenshot Inspector & Lightbox**: Native **Windows 10/11 WinRT `Windows.Media.Ocr`** offline CJK/English text extraction, smooth pan/zoom lightbox, and exact-coordinate `Uniform` pixel eyedropper.
  - **`CF_HDROP` File List Inspector**: Background async path existence validation (with UNC timeout protection), one-click Windows/Unix/Quoted path conversion, and broken-link relocator.
- **Dynamic System Tray & 6-Tab Settings Center**: Light Fluent / Dark Mica / System theme, surface-brush translucency (keeping text 100% crisp), custom accent colors, global & in-window hotkey recorder with conflict detection, and **in-app auto-update**.

### 2. Developer Productivity Tools
- **23 Special Paste Transforms**: Case conversions, camelCase/PascalCase/snake_case, trim/deduplicate/join lines, JSON/SQL formatting, safe Base64 encode/decode, Posixify paths, URL slug, ASCII filter, trailing newline, GUID/timestamp generation, **LaTeX delimiter wrap/strip (`$...$` / `$$...$$` / unwrap)**, and **URL tracking parameter sanitizer**.
- **Dynamic Snippet Templates**: Instant variable expansion on paste: `{{date}}`, `{{date:yyyy/MM/dd}}`, `{{time}}`, `{{datetime}}`, `{{iso8601}}`, `{{unix}}`, `{{uuid}}`, `{{random:8}}`, `{{clipboard}}`, `{{machine}}`, and `{{user}}`.
- **Sequential Paste Queue**: Queue multiple selected clips and paste them sequentially in FIFO order with automatic pointer advancement.
- **Clip Unified Diff**: Compare any two selected text clips (or current vs. latest) with colorized `+added / -removed` stats and line-level diff output.

### 3. End-to-End Encrypted LAN Sync 3.0 (Ditto Friends)
- **ECDHE-PSK Forward-Secret Handshake + AES-256-GCM + PBKDF2-SHA256 (600,000 iterations) + Per-Frame HKDF Salt**: Two-stage authenticated handshake (`NC3H` ≤ 4 KB pre-auth frame cap + O(1) `KeyId` in-memory cache). Each session derives independent directional keys (`C2S` / `S2C`) from ephemeral NIST P-256 ECDHE + PSK; every frame uses a fresh 128-bit random salt and 96-bit nonce with mutual challenge binding, timestamp-window + nonce deduplication replay defense, self-reflection suppression, and unauthenticated payload OOM/CPU DoS protection.
- **Zero-Base64 Binary Protocol (`NC3B` / `NC3P` v3)**: Streams PNG screenshots directly inside encrypted binary frames (eliminating 33% Base64 overhead), broadcasts concurrently with bounded parallelism, and preserves re-broadcast capability when a LAN-received item is copied again locally.
- **Multi-NIC Directed Subnet UDP Discovery & Short Pairing Codes (`NC2-...`)**: Probes all active IPv4 interfaces automatically and lets you pair devices with a single copy/paste pairing code. Shared secrets are persisted encrypted with **Windows DPAPI**.

### 4. Security, Privacy & High-Performance Persistence
- **Native Win32 Clipboard Gateway**: Single-lock atomic capture honoring `ExcludeClipboardContentFromMonitorProcessing` and `CanUploadToCloudClipboard` privacy hints, zero-overhead self-write suppression via `GetClipboardSequenceNumber()`, lossless PNG alpha and Office rich format preservation, and UIPI elevated-window paste warnings.
- **SQLite WAL + FTS5 (Schema v11)**: Millisecond CJK trigram full-text search, covering stats index (`idx_entries_stats_cover`) with in-flight query coalescing, isolated `url_previews` TTL/LRU cache table (excluded from `.ncbak`/JSON exports), streaming zero-LOH SHA-256 deduplication, bounded LRU async bitmap & LaTeX render cache, scheduled expiry cleanup, **`Ditto.db` import**, and **`.ncbak` archive backup/restore** protected against Zip Slip & Zip Bombs.
- **Strict Never-Log Privacy Policy**: Clipboard bodies, LaTeX source, URL paths/queries, and page titles are systematically redacted from all diagnostic logs (enforced by automated architecture tests).

---

## Installation & Auto-Update

Download the latest release from [**GitHub Releases**](https://github.com/lyxlucky/netclip/releases):

| Package | Target Use Case | Auto-Update Behavior |
| :--- | :--- | :--- |
| **`NetClip-Setup-win-x64.exe`** *(Recommended)* | Self-contained **Inno Setup 6** installer. Defaults to per-user install (`%LocalAppData%\Programs\NetClip`) with **zero UAC prompt**; interactive setup also supports all-users install. | **Full in-app silent upgrade**: HTTPS GitHub host & redirect allowlist → mandatory `SHA256SUMS.txt` digest check → PE header validation → graceful mutex/SQLite/LAN shutdown → silent install & auto-relaunch. |
| **`NetClip-win-x64-self-contained.zip`** | Portable single-file bundle with embedded .NET 10 runtime (no prerequisites). | Notifies on new releases and opens GitHub Releases in your browser. |
| **`NetClip-win-x64-net10.zip`** | Lightweight single-file bundle (~37 MB, requires .NET 10 Desktop Runtime). | Notifies on new releases and opens GitHub Releases in your browser. |

> **Portable Mode**: Create an empty `portable.flag` file beside `NetClip.exe` to store the database, images, cache, and logs locally inside the application folder instead of `%LocalAppData%\NetClip`.
>
> **Verify Downloads**: Every release ships with `SHA256SUMS.txt`. Verify integrity in PowerShell via `Get-FileHash NetClip-Setup-win-x64.exe -Algorithm SHA256`.

---

## Performance Benchmarks

Measured on real hardware (**Intel Core i5-12600KF**, Windows 11 x64, **.NET 10 Release**, BenchmarkDotNet + 10,000-entry SQLite WAL/FTS5 stress harness + standalone process startup profiling):

| Workload / Metric | Measured Result | Notes |
| :--- | ---: | :--- |
| **Streaming SHA-256 (~456 KB text)** | **215.6 μs** | **393 B** managed allocation (0 Gen0 / zero LOH) |
| **10,000-Row SQLite Timeline Page 1** (`Limit=100`) | **0.45 ms P50** | 0.80 ms P95 — well under a 16.6 ms UI frame |
| **10,000-Row Chinese Trigram FTS5 Search** | **3.80 ms P50** | 12-thread concurrent R/W: **0 `SQLITE_BUSY` errors** |
| **10,000-Row `GetStatsAsync()` (Schema v11)** | **2.31 ms Mean** | **2.59 ms P99** via covering index + in-flight coalescing |
| **LAN 3.0 AES-256-GCM (1 MB PNG payload)** | **2,717 MB/s** | Hardware AES-NI; PBKDF2 O(1) cache hit: **~1 μs** |
| **Offline Skia LaTeX Render (2x DPI, warm)** | **1.81 – 9.81 ms** | Inline `$E=mc^2$` to complex integrals + LRU cache |
| **Tray-Minimized Startup (`--minimized`, 5k DB)** | **746.8 ms** | Warm launch with lazy window/VM initialization |
| **Idle Tray Resident Memory (`--minimized`, 5k DB)** | **62.7 MB Private** | 121.6 MB Working Set (self-contained single-file) |

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + ~` / `Alt + V` | Open Quick Paste popup globally *(customizable in Settings)* |
| `Ctrl + Alt + V` | Open Full Desktop Workbench globally |
| `Ctrl + 1` – `Ctrl + 9` | Instant-paste the top 9 clips |
| `Enter` / `Shift + Enter` | Paste immediately / Paste as plain text |
| `Space` | Open image Lightbox & offline WinRT OCR preview |
| `Ctrl + F` | Focus search bar (supports `/regex/`, `*wildcard*`, `type:json`, `type:latex`, `type:url`, `app:code`) |
| `Ctrl + E` / `Ctrl + P` | Edit clip (with live LaTeX split preview) / Pin or unpin |
| `Ctrl + M` / `Ctrl + Z` | Merge-paste selected clips / Undo delete within 5 seconds |
| `Ctrl + ,` / `Esc` | Open Settings Center / Clear search or dismiss popup |

---

## Project Architecture

```text
netclip/
├── Directory.Build.props                # Unified .NET 10 / Nullable / deterministic build settings
├── Directory.Packages.props             # Central Package Management (CPM) version locks
├── coverlet.runsettings                 # Coverlet code coverage filtering rules
├── NetClip.sln
├── assets/
│   └── screenshots/                     # Real Avalonia + Skia rendered UI screenshots for docs
├── installer/
│   ├── NetClip.iss                      # Inno Setup 6 script (per-user zero-UAC default, silent auto-update, EN/ZH-CN)
│   └── Languages/ChineseSimplified.isl  # Simplified Chinese Inno Setup 6 UI language pack
├── scripts/
│   ├── build-installer.ps1              # One-click self-contained Inno Setup installer + SHA256SUMS.txt builder
│   └── test.ps1                         # Layered test runner + Coverlet/ReportGenerator coverage gates
├── src/
│   ├── NetClip.Core/                    # Domain models, streaming SHA-256, LaTeX/URL parsers, tokenizer, templates, Diff
│   ├── NetClip.Infrastructure/          # SQLite WAL/FTS5 (v11), safe URL preview/cache, LAN 3.0 sync, backup, Never-Log
│   ├── NetClip.Platform.Windows/        # Win32 clipboard gateway, WinRT OCR, MSAA caret tracking, DPAPI, hotkeys, UWP
│   └── NetClip.App/                     # Avalonia 12 Fluent v2 multi-window UI, Skia LaTeX cache, 6-state URL preview
├── tests/
│   ├── NetClip.TestKit/                 # Shared test harness (Workspace Fixture, NSubstitute, FakeTimeProvider, Bogus)
│   ├── NetClip.Tests/                   # xUnit v3 unit, integration, concurrency, CsCheck fuzzing & Verify snapshots
│   ├── NetClip.Tests.Ui/                # Avalonia 12 Headless + Skia real rendering, drag-drop & keyboard UI tests
│   └── NetClip.Tests.Architecture/      # NetArchTest layering, Never-Log & engineering guardrail tests
└── benchmarks/
    └── NetClip.Benchmarks/              # BenchmarkDotNet hot-path latency & allocation benchmarks
```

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

# Run full layered test suite (620+ xUnit v3, Avalonia Headless Skia UI, fuzzing, snapshot & architecture tests)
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

- **SQLite Database**: `%LocalAppData%\NetClip\netclip.db`
- **Screenshot Storage**: `%LocalAppData%\NetClip\images\`
- **URL Preview Thumbnail Cache**: `%LocalAppData%\NetClip\cache\url_previews\` *(configurable quota & TTL)*
- **Diagnostic Logs (Never-Log Redacted)**: `%LocalAppData%\NetClip\logs\`

---

## License

NetClip is open-source software licensed under the [MIT License](LICENSE).

<div align="center">
<sub>Read in another language: <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a></sub>
</div>
