using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed class PasteBlockedByElevationEventArgs : EventArgs
{
    public PasteExecutionResult Result { get; }
    public string TargetProcessLabel { get; }
    public string UserMessage { get; }

    public PasteBlockedByElevationEventArgs(
        PasteExecutionResult result,
        string targetProcessLabel,
        string userMessage)
    {
        Result = result;
        TargetProcessLabel = targetProcessLabel;
        UserMessage = userMessage;
    }
}

/// <summary>
/// Unified paste execution pipeline shared by MainWindow, TrayPopoverWindow, and global hotkeys.
/// Resolves target process name, applies per-app CustomPasteRules, honors PasteDelayMs,
/// increments paste_count when pasting history entries, and surfaces UIPI elevation blocks.
/// </summary>
public sealed class PasteExecutionCoordinator
{
    private readonly IClipboardHistoryService _historyService;
    private readonly IForegroundWindowService _foregroundWindowService;
    private readonly ILogger<PasteExecutionCoordinator> _logger;

    public event EventHandler<PasteBlockedByElevationEventArgs>? BlockedByElevation;

    public PasteExecutionCoordinator(
        IClipboardHistoryService historyService,
        IForegroundWindowService foregroundWindowService,
        ILogger<PasteExecutionCoordinator>? logger = null)
    {
        _historyService = historyService;
        _foregroundWindowService = foregroundWindowService;
        _logger = logger ?? NullLogger<PasteExecutionCoordinator>.Instance;
    }

    public async Task<PasteExecutionResult> RestoreAndPasteToTargetAsync(
        nint targetHwnd,
        string? fallbackProcessName = null,
        CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginPasteScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        var settings = _historyService.CurrentSettings;
        var targetProcess = _foregroundWindowService.GetProcessNameForWindow(targetHwnd);
        if (string.IsNullOrWhiteSpace(targetProcess))
        {
            targetProcess = fallbackProcessName;
        }

        var shortcut = settings.ResolvePasteShortcut(targetProcess);
        var result = await _foregroundWindowService
            .RestoreAndPasteAsync(targetHwnd, shortcut, settings.PasteDelayMs, ct)
            .ConfigureAwait(false);
        var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;

        var procLabel = !string.IsNullOrWhiteSpace(result.TargetProcessName)
            ? result.TargetProcessName!
            : (!string.IsNullOrWhiteSpace(targetProcess) ? targetProcess! : Loc.T(LKeys.Core_Paste_TargetAppFallback));

        if (result.BlockedByElevation)
        {
            var message = Loc.F(LKeys.Core_Paste_BlockedByElevation, procLabel);
            _logger.AutoPasteBlockedByUipi(procLabel, shortcut.ToString(), elapsedMs);
            BlockedByElevation?.Invoke(this, new PasteBlockedByElevationEventArgs(result, procLabel, message));
        }
        else if (result.Succeeded)
        {
            _logger.AutoPasteCompleted(procLabel, shortcut.ToString(), settings.PasteDelayMs, true, elapsedMs);
        }
        else
        {
            _logger.AutoPasteFailed(procLabel, shortcut.ToString(), elapsedMs);
        }

        return result;
    }

    public async Task<PasteExecutionResult> PasteEntryToTargetAsync(
        ClipboardEntry entry,
        nint targetHwnd,
        bool allowAutoPaste = true,
        bool forcePlainText = false,
        string? textOverride = null,
        string? fallbackProcessName = null,
        CancellationToken ct = default)
    {
        var copied = await _historyService
            .CopyToClipboardAsync(
                entry,
                countAsPaste: allowAutoPaste,
                forcePlainText: forcePlainText,
                textOverride: textOverride,
                ct: ct)
            .ConfigureAwait(false);
        if (!copied)
        {
            return new PasteExecutionResult(false);
        }

        if (allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect && targetHwnd != 0)
        {
            return await RestoreAndPasteToTargetAsync(targetHwnd, fallbackProcessName, ct).ConfigureAwait(false);
        }

        return new PasteExecutionResult(true);
    }

    public async Task<PasteExecutionResult> PasteCopyBufferToTargetAsync(
        int slot,
        nint targetHwnd,
        bool allowAutoPaste = true,
        string? fallbackProcessName = null,
        CancellationToken ct = default)
    {
        var copied = await _historyService.PasteFromCopyBufferAsync(slot, ct).ConfigureAwait(false);
        if (!copied)
        {
            return new PasteExecutionResult(false);
        }

        if (allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect && targetHwnd != 0)
        {
            return await RestoreAndPasteToTargetAsync(targetHwnd, fallbackProcessName, ct).ConfigureAwait(false);
        }

        return new PasteExecutionResult(true);
    }

    public async Task<PasteExecutionResult> PasteTransientTextToTargetAsync(
        string text,
        nint targetHwnd,
        bool allowAutoPaste = true,
        string? fallbackProcessName = null,
        CancellationToken ct = default)
    {
        var copied = await _historyService.CopyTransientTextAsync(text, ct).ConfigureAwait(false);
        if (!copied)
        {
            return new PasteExecutionResult(false);
        }

        if (allowAutoPaste && targetHwnd != 0)
        {
            return await RestoreAndPasteToTargetAsync(targetHwnd, fallbackProcessName, ct).ConfigureAwait(false);
        }

        return new PasteExecutionResult(true);
    }
}
