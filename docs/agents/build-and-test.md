# Build and Test (Agent Reference)

Operational gotchas for building, testing, and editing localization files in this repo on Windows.

## Build and test commands

- **Official scripts**: use `scripts/test.ps1` and `scripts/lint.ps1` (see `.github/workflows/ci.yml` for full CI gates).
- **Single-proc MSBuild in sandboxed shells**: multi-proc MSBuild node pipes can fail inside restricted Windows sandboxes. Pass `-SingleProc` to `scripts/test.ps1` / `scripts/lint.ps1`, or build once directly with:

  ```powershell
  dotnet build NetClip.sln --configuration Release --no-restore -p:TreatWarningsAsErrors=true -m:1 /nodeReuse:false
  ```

- **Build once, test sequentially with `--no-build`**: after building, run test projects one at a time with `--no-build` (or `scripts/test.ps1 -NoBuild`). Running two `dotnet test` commands concurrently against `NetClip.sln` collides on shared `NetClip.App.pdb` (`CS2012`).
- **Fast inner loop**: during TDD iterations, build only the target test project (e.g., `dotnet build tests/NetClip.Tests/NetClip.Tests.csproj --configuration Release --no-restore -p:TreatWarningsAsErrors=true -m:1 /nodeReuse:false` or `tests/NetClip.Tests.Ui/NetClip.Tests.Ui.csproj`) to skip `NetClip.Benchmarks` and `NetClip.Tests.E2E`, then filter a single test class via `dotnet test tests/NetClip.Tests/NetClip.Tests.csproj --configuration Release --no-build --filter "FullyQualifiedName~<ClassName>"`. Reserve `NetClip.sln` or `scripts/test.ps1 -Category All -SkipE2E -SingleProc` for the final gate.

## Localization and PowerShell 5.1

- **Lookup with `rg -n` first**: `LKeys.cs`, `zh-CN.json`, and `en-US.json` are large; search keys with `rg -n` and read targeted line ranges instead of re-reading full files.
- **Edit catalogs with `scripts/sync_loc.py`**: use `python scripts/sync_loc.py --set <Key> "<zh>" "<en>"` (or `--from-json <file>` / `--check`) to preserve UTF-8 no-BOM, LF line endings, case-insensitive key ordering, and `LKeys.cs` 1:1 symmetry without diff churn.
- **UTF-8 in PowerShell 5.1**: `Get-Content` defaults to ANSI on Windows PowerShell 5.1 and corrupts Chinese JSON. Always pass `-Encoding UTF8` (or use `python` with `encoding='utf-8'`).

## UI and headless test gotchas

- **Sync E2E PageObjects when moving `AutomationId` controls**: tucking or moving any button/input with `AutomationProperties.AutomationId` (e.g., into a `MenuFlyout` or `Expander`) requires updating `tests/NetClip.Tests.E2E/PageObjects/` so FlaUI opens the container first.
- **Avalonia `MenuFlyout` binding in headless tests**: `MenuItem.Command` inside `<Button.Flyout><MenuFlyout>` stays `null` until `flyout.ShowAt(button)` + `Dispatcher.UIThread.RunJobs()` attaches the popup; call `flyout.Hide()` afterward.
- **Language hot-switch tests**: use `Loc.ApplyLanguage(...)` (restoring the previous language in `finally`) to fire `Loc.LanguageChanged`. `Loc.BeginScopedLanguage(...)` is async-local only and does not notify UI listeners.
- **Oversized file line-count ratchets**: `CodeStyleAndHygieneRulesTests.cs` enforces line ceilings on legacy oversized files (e.g., `MainWindowViewModel.Fluent.cs`). Extract new helper logic into focused services when close to a ceiling.

## Automated architecture guardrails

`tests/NetClip.Tests.Architecture/` enforces formatting/encoding (UTF-8 no-BOM + LF on `.cs`/`.axaml` and localization `.json`), case-insensitive localization key order, plain-language terminology ratchets (`PlainLanguageGuardrailTests`), `[LoggerMessage]` direct-call ratchets, global log `EventId` uniqueness, file line-count ceilings, and `LKeys`/JSON catalog symmetry. Run `scripts/test.ps1 -Category Architecture -NoBuild` after editing `src/`.
