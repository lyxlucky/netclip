using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.Services;

public sealed record PasteTargetContext(
    bool IsQuickPasteVisible,
    nint QuickPasteCapturedHwnd,
    bool IsQuickPasteAlwaysOpenLocked,
    bool IsMainWindowVisible,
    nint MainWindowCapturedHwnd);

public sealed record AppBootstrapCoreResult(
    AppSettings Settings,
    double HistoryInitMs,
    double LanStartMs,
    bool ShouldShowWorkbenchOnStartup);

public sealed record TrayMenuHeaderSnapshot(
    string OpenQuickPasteHeader,
    string OpenWorkbenchHeader,
    string PlainTextLatestHeader,
    string BroadcastLanHeader,
    string OpenPopoverHeader,
    string TogglePauseHeader,
    string Pause15MinHeader,
    string SettingsHeader,
    string AboutHeader,
    string ExitHeader);

public sealed record TrayLeftClickDecision(
    TrayLeftClickAction Action,
    nint TargetHwnd,
    string? TargetProcessName);

public sealed record RestartFlowOutcome(
    bool Started,
    bool AlreadyInProgress,
    bool DevModeManualRestartRequired,
    string? ErrorMessage);

/// <summary>
/// Pure &amp; testable runtime orchestration helpers extracted from App.axaml.cs
/// covering paste target resolution, startup bootstrap &amp; maintenance, tray menu localization,
/// clipboard capture &amp; LAN auto-write handling, update installer launching, and restart flows.
/// </summary>
public static class AppSessionOrchestrator
{
    public static nint ResolvePasteTargetHandle(
        PasteActionRequestedEventArgs e,
        PasteTargetContext context,
        IForegroundWindowService? foregroundWindowService)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);

        if (e.TargetWindowHandle.HasValue)
        {
            return e.TargetWindowHandle.Value;
        }

        if (e.UseLastExternalForeground)
        {
            return foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
        }

        if (context.IsQuickPasteVisible)
        {
            return context.QuickPasteCapturedHwnd;
        }

        if (context.IsMainWindowVisible)
        {
            return context.MainWindowCapturedHwnd;
        }

        return foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
    }

    public static async Task ExecuteHideAndPasteAsync(
        PasteActionRequestedEventArgs e,
        PasteTargetContext context,
        IClipboardHistoryService? historyService,
        IForegroundWindowService? foregroundWindowService,
        PasteExecutionCoordinator? pasteCoordinator,
        Action hideQuickPaste,
        Action hideMainWindow,
        Action<string> notifyStatus,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(hideQuickPaste);
        ArgumentNullException.ThrowIfNull(hideMainWindow);
        ArgumentNullException.ThrowIfNull(notifyStatus);

        var targetHwnd = ResolvePasteTargetHandle(e, context, foregroundWindowService);

        var autoHide = historyService?.CurrentSettings.AutoHideQuickPasteAfterPaste ?? true;
        if (context.IsQuickPasteVisible && autoHide && !context.IsQuickPasteAlwaysOpenLocked)
        {
            hideQuickPaste();
        }

        if (e.AutoPaste && targetHwnd != nint.Zero && pasteCoordinator is not null)
        {
            if (!context.IsQuickPasteVisible && context.IsMainWindowVisible)
            {
                hideMainWindow();
            }

            var result = await pasteCoordinator.RestoreAndPasteToTargetAsync(targetHwnd, ct: ct).ConfigureAwait(false);
            if (!result.Succeeded && !result.BlockedByElevation)
            {
                notifyStatus(Loc.T(LKeys.App_Status_CopiedPressCtrlV));
            }
        }
        else if (e.AutoPaste && targetHwnd == nint.Zero)
        {
            notifyStatus(Loc.T(LKeys.App_Status_CopiedNoExternalTarget));
        }
    }

    public static async Task<AppBootstrapCoreResult> InitializeCoreRuntimeAsync(
        IClipboardHistoryService historyService,
        ILoggingControlService? loggingControl,
        ILanSyncService? lanSyncService,
        bool startMinimizedRequested,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(historyService);

        var historySw = Stopwatch.GetTimestamp();
        await historyService.InitializeAsync(ct).ConfigureAwait(false);
        var historyInitMs = Stopwatch.GetElapsedTime(historySw).TotalMilliseconds;

        var settings = historyService.CurrentSettings;
        Loc.ApplyLanguage(settings.Language);
        loggingControl?.ApplySettings(
            settings.LogLevel,
            settings.AutoRevertDebugLogAfter30Min,
            settings.EnableStructuredJsonLog);
        loggingControl?.PruneExpiredLogs(settings.LogRetentionDays);

        // Ensure a persistent DeviceId exists for DHCP auto-roam and reliable self-filtering
        if (string.IsNullOrWhiteSpace(settings.LanDeviceId))
        {
            settings = settings with { LanDeviceId = Guid.NewGuid().ToString("N") };
            await historyService.UpdateSettingsAsync(settings, ct).ConfigureAwait(false);
        }

        double lanStartMs = 0;
        if (settings.LanSyncEnabled && lanSyncService is not null)
        {
            var lanSw = Stopwatch.GetTimestamp();
            // Persist auto-generated shared key before starting listener so UI & daemon never diverge
            if (string.IsNullOrWhiteSpace(settings.LanSyncSharedKey) ||
                settings.LanSyncSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
            {
                settings = settings with { LanSyncSharedKey = LanCryptoHelper.GenerateRandomSharedKey() };
                await historyService.UpdateSettingsAsync(settings, ct).ConfigureAwait(false);
            }

            await lanSyncService.StartAsync(settings.LanSyncPort, settings.LanSyncSharedKey, settings.LanDeviceName, ct)
                .ConfigureAwait(false);
            lanStartMs = Stopwatch.GetElapsedTime(lanSw).TotalMilliseconds;
        }

        var shouldShowWorkbenchOnStartup =
            settings.HasCompletedOnboarding &&
            !startMinimizedRequested &&
            !settings.StartMinimizedToTray;

        return new AppBootstrapCoreResult(settings, historyInitMs, lanStartMs, shouldShowWorkbenchOnStartup);
    }

    public static async Task<ClipboardEntry?> HandleClipboardChangedAsync(
        IClipboardHistoryService historyService,
        ILanSyncService? lanSyncService,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(historyService);

        using var captureScope = logger is not null
            ? LogCorrelation.BeginCaptureScope(logger, out _)
            : null;
        try
        {
            var captured = await historyService.CaptureCurrentClipboardAsync(ct).ConfigureAwait(false);
            if (LanSyncService.ShouldBroadcastCapturedClip(captured, historyService.CurrentSettings, lanSyncService))
            {
                await lanSyncService!.BroadcastClipAsync(captured!, ct).ConfigureAwait(false);
            }

            return captured;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            logger?.ClipboardCaptureHandlerFailed(ex);
            return null;
        }
    }

    public static async Task<bool> HandleLanClipReceivedAsync(
        ClipboardEntry entry,
        IClipboardHistoryService? historyService,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (historyService is null || !historyService.CurrentSettings.LanAutoWriteReceivedToClipboard)
        {
            return false;
        }

        try
        {
            await historyService.CopyToClipboardAsync(entry, countAsPaste: false, ct: ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            logger?.LanAutoClipboardWriteFailed(entry.Id, ex.Message);
            return false;
        }
    }

    public static async Task RunStartupOrphanImageCleanupAsync(
        IClipboardHistoryService? historyService,
        ILogger? logger,
        TimeSpan delay,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        if (historyService is null)
        {
            return;
        }

        try
        {
            await DelayAsync(delay, timeProvider, ct).ConfigureAwait(false);
            await historyService.CleanupOrphanImagesAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.StartupOrphanCleanupError(ex.Message);
        }
    }

    public static async Task RunStartupUrlPreviewCacheMaintenanceAsync(
        IUrlPreviewService? urlPreviewService,
        ILogger? logger,
        TimeSpan delay,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        if (urlPreviewService is null)
        {
            return;
        }

        try
        {
            await DelayAsync(delay, timeProvider, ct).ConfigureAwait(false);
            await urlPreviewService.PruneCacheAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.StartupOrphanCleanupError($"UrlPreviewCacheMaintenance: {ex.Message}");
        }
    }

    public static async Task RunStartupUpdateMaintenanceAndCheckAsync(
        IAppUpdateService? appUpdateService,
        AppSettings settings,
        ILogger? logger,
        TimeSpan cleanupDelay,
        TimeSpan checkDelay,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (appUpdateService is null)
        {
            return;
        }

        try
        {
            await DelayAsync(cleanupDelay, timeProvider, ct).ConfigureAwait(false);
            appUpdateService.CleanupStaleUpdateDownloads();

            if (!settings.HasCompletedOnboarding || !settings.AutoCheckUpdatesOnStartup)
            {
                return;
            }

            await DelayAsync(checkDelay, timeProvider, ct).ConfigureAwait(false);
            await appUpdateService.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.StartupUpdateCheckError(ex.Message);
        }
    }

    public static string BuildLanBroadcastMenuHeader(AppSettings settings, int onlineLanPeers)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LanSyncEnabled
            ? (onlineLanPeers > 0
                ? Loc.F(LKeys.Tray_Menu_BroadcastLanOnline, onlineLanPeers)
                : Loc.T(LKeys.Tray_Menu_BroadcastLan))
            : Loc.T(LKeys.Tray_Menu_BroadcastLanDisabled);
    }

    public static string BuildAboutMenuHeader(UpdateCheckResult? lastUpdateCheckResult)
    {
        return lastUpdateCheckResult is { Succeeded: true, HasUpdate: true } &&
               !string.IsNullOrWhiteSpace(lastUpdateCheckResult.LatestVersion)
            ? Loc.F(LKeys.Tray_Menu_AboutWithUpdate, lastUpdateCheckResult.LatestVersion)
            : Loc.T(LKeys.Tray_Menu_About);
    }

    public static TrayMenuHeaderSnapshot BuildTrayMenuHeaders(
        AppSettings settings,
        DateTimeOffset? capturePausedUntilUtc,
        int onlineLanPeers,
        UpdateCheckResult? lastUpdateCheckResult,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var isTemporarilyPaused = capturePausedUntilUtc.HasValue;
        var isActivelyListening = settings.CaptureEnabled && !isTemporarilyPaused;

        var openQuick = settings.HasQuickPasteHotkey
            ? Loc.F(LKeys.Tray_Menu_OpenQuickPasteWithHotkey, settings.FormatHotkeyDisplay())
            : Loc.T(LKeys.Tray_Menu_OpenQuickPaste);

        var openWorkbench = AppSettings.HasHotkey(settings.WorkbenchHotkeyModifiers, settings.WorkbenchHotkeyKey)
            ? Loc.F(LKeys.Tray_Menu_OpenWorkbenchWithHotkey, AppSettings.FormatHotkey(settings.WorkbenchHotkeyModifiers, settings.WorkbenchHotkeyKey))
            : Loc.T(LKeys.Tray_Menu_OpenWorkbench);

        var plainTextLatest = AppSettings.HasHotkey(settings.PlainTextPasteHotkeyModifiers, settings.PlainTextPasteHotkeyKey)
            ? Loc.F(LKeys.Tray_Menu_PlainTextLatestWithHotkey, AppSettings.FormatHotkey(settings.PlainTextPasteHotkeyModifiers, settings.PlainTextPasteHotkeyKey))
            : Loc.T(LKeys.Tray_Menu_PlainTextLatest);

        var broadcastLan = BuildLanBroadcastMenuHeader(settings, onlineLanPeers);
        var openPopover = Loc.T(LKeys.Tray_Menu_OpenPopover);
        var togglePause = isActivelyListening
            ? Loc.T(LKeys.Tray_Menu_PauseCapture)
            : Loc.T(LKeys.Tray_Menu_ResumeCapture);

        string pause15Min;
        if (isTemporarilyPaused && capturePausedUntilUtc.HasValue)
        {
            var remainingMin = Math.Max(1, (int)Math.Ceiling((capturePausedUntilUtc.Value - nowUtc).TotalMinutes));
            pause15Min = Loc.F(LKeys.Tray_Menu_ExtendPause15Min, remainingMin);
        }
        else
        {
            pause15Min = Loc.T(LKeys.Tray_Menu_Pause15Min);
        }

        return new TrayMenuHeaderSnapshot(
            OpenQuickPasteHeader: openQuick,
            OpenWorkbenchHeader: openWorkbench,
            PlainTextLatestHeader: plainTextLatest,
            BroadcastLanHeader: broadcastLan,
            OpenPopoverHeader: openPopover,
            TogglePauseHeader: togglePause,
            Pause15MinHeader: pause15Min,
            SettingsHeader: Loc.T(LKeys.Tray_Menu_Settings),
            AboutHeader: BuildAboutMenuHeader(lastUpdateCheckResult),
            ExitHeader: Loc.T(LKeys.Tray_Menu_Exit));
    }

    public static TrayLeftClickDecision ResolveTrayLeftClick(
        AppSettings? settings,
        IForegroundWindowService? foregroundWindowService)
    {
        var action = settings?.TrayLeftClickAction ?? TrayLeftClickAction.OpenTrayPopover;
        if (action == TrayLeftClickAction.OpenTrayPopover)
        {
            return new TrayLeftClickDecision(action, nint.Zero, null);
        }

        var hwnd = foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
        var procName = hwnd != nint.Zero && action == TrayLeftClickAction.OpenQuickPaste
            ? foregroundWindowService?.GetProcessNameForWindow(hwnd)
            : null;
        return new TrayLeftClickDecision(action, hwnd, procName);
    }

    public static async Task RunUiTaskSafelyAsync(
        Func<Task> action,
        string context,
        ILogger? logger,
        Action<string> notifyStatus)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(notifyStatus);

        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or user cancellation
        }
        catch (Exception ex)
        {
            logger?.UiActionFailed(ex, context);
            notifyStatus(UserErrorMessageMapper.Default.MapActionFailure(context, ex));
        }
    }

    public static RestartFlowOutcome ExecuteRestartFlow(
        string? executablePath,
        int currentProcessId,
        bool isDesktopLifetimeAvailable,
        ref int restartInitiatedFlag,
        Action releaseResourcesBeforeSpawn,
        Func<ProcessStartInfo, bool> startReplacementProcess,
        Action releaseSingleInstanceAndShutdown,
        Action<Exception> rollbackServices,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(releaseResourcesBeforeSpawn);
        ArgumentNullException.ThrowIfNull(startReplacementProcess);
        ArgumentNullException.ThrowIfNull(releaseSingleInstanceAndShutdown);
        ArgumentNullException.ThrowIfNull(rollbackServices);

        var checkExists = fileExists ?? File.Exists;
        var canSelfRestart =
            !string.IsNullOrWhiteSpace(executablePath) &&
            !string.Equals(Path.GetFileName(executablePath), "dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
            checkExists(executablePath) &&
            isDesktopLifetimeAvailable;

        if (!canSelfRestart)
        {
            return new RestartFlowOutcome(
                Started: false,
                AlreadyInProgress: false,
                DevModeManualRestartRequired: true,
                ErrorMessage: Loc.T(LKeys.App_Status_DevModeManualRestart));
        }

        if (Interlocked.Exchange(ref restartInitiatedFlag, 1) != 0)
        {
            return new RestartFlowOutcome(
                Started: false,
                AlreadyInProgress: true,
                DevModeManualRestartRequired: false,
                ErrorMessage: null);
        }

        string? errorMessage = null;
        Exception? failureEx = null;
        var started = ProcessRestartHelper.ExecuteRestart(
            releaseResourcesBeforeSpawn: releaseResourcesBeforeSpawn,
            startNewProcess: () =>
            {
                var startInfo = ProcessRestartHelper.BuildRestartProcessStartInfo(executablePath!, currentProcessId);
                return startReplacementProcess(startInfo);
            },
            releaseSingleInstanceAndShutdown: releaseSingleInstanceAndShutdown,
            onStartFailedRollback: ex =>
            {
                failureEx = ex;
                errorMessage = UserErrorMessageMapper.Default.MapAutoRestartFailure(ex);
            });

        if (!started && failureEx is not null)
        {
            Interlocked.Exchange(ref restartInitiatedFlag, 0);
            rollbackServices(failureEx);
        }

        return new RestartFlowOutcome(
            Started: started,
            AlreadyInProgress: false,
            DevModeManualRestartRequired: false,
            ErrorMessage: errorMessage);
    }

    public static bool TryExecuteUpdateInstallerLaunch(
        IAppUpdateService? appUpdateService,
        bool isDesktopLifetimeAvailable,
        string installerPath,
        int currentProcessId,
        ref int restartInitiatedFlag,
        Action releaseResourcesBeforeSpawn,
        Func<InstallerLaunchPlan, bool> startInstallerProcess,
        Action releaseSingleInstanceAndShutdown,
        Action rollbackServices,
        ILogger? logger,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(releaseResourcesBeforeSpawn);
        ArgumentNullException.ThrowIfNull(startInstallerProcess);
        ArgumentNullException.ThrowIfNull(releaseSingleInstanceAndShutdown);
        ArgumentNullException.ThrowIfNull(rollbackServices);

        errorMessage = null;
        if (appUpdateService is null || !isDesktopLifetimeAvailable)
        {
            errorMessage = UserErrorMessageMapper.Default.MapUpdateError(UpdateErrorKind.LaunchUnsupportedEnvironment);
            return false;
        }

        if (!appUpdateService.TryCreateInstallerLaunchPlan(
                installerPath,
                currentProcessId,
                launchMinimizedAfterUpdate: false,
                out var plan,
                out var planError) || plan is null)
        {
            errorMessage = planError;
            logger?.LaunchUpdateInstallerFailed(null, LogCorrelation.FileNameOnly(installerPath), planError ?? string.Empty);
            return false;
        }

        if (Interlocked.Exchange(ref restartInitiatedFlag, 1) != 0)
        {
            errorMessage = UserErrorMessageMapper.Default.MapUpdateError(UpdateErrorKind.LaunchInProgress);
            return false;
        }

        string? failureDetail = null;
        Exception? failureEx = null;
        var started = ProcessRestartHelper.ExecuteRestart(
            releaseResourcesBeforeSpawn: releaseResourcesBeforeSpawn,
            startNewProcess: () => startInstallerProcess(plan),
            releaseSingleInstanceAndShutdown: () =>
            {
                logger?.LaunchingUpdateInstaller(LogCorrelation.FileNameOnly(plan.ExecutablePath));
                releaseSingleInstanceAndShutdown();
            },
            onStartFailedRollback: ex =>
            {
                failureEx = ex;
                failureDetail = UserErrorMessageMapper.Default.MapUpdateError(UpdateErrorKind.LaunchFailedOrCancelled);
                logger?.LaunchUpdateInstallerFailed(ex, LogCorrelation.FileNameOnly(plan.ExecutablePath), ex.Message);
            });

        if (!started && failureEx is not null)
        {
            Interlocked.Exchange(ref restartInitiatedFlag, 0);
            rollbackServices();
        }

        errorMessage = failureDetail;
        return started;
    }

    public static (string SharedKey, int Port) ResolveLanPairingDefaults(
        AppSettings settings,
        string? draftSharedKey,
        int? draftPort)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var effectiveKey = !string.IsNullOrWhiteSpace(draftSharedKey) ? draftSharedKey : settings.LanSyncSharedKey;
        var effectivePort = draftPort is >= 1024 and <= 65534 ? draftPort.Value : settings.LanSyncPort;
        return (effectiveKey, effectivePort);
    }

    public static bool ShouldRefreshTrayIcon(
        TrayIconVisualState? lastAppliedState,
        bool? lastAppliedDark,
        TrayIconVisualState nextState,
        bool nextDark)
        => lastAppliedState != nextState || lastAppliedDark != nextDark;

    public static void DispatchNamedHotkey(
        HotkeyDispatchDecision decision,
        Action<nint, string?> toggleQuickPaste,
        Action<nint> toggleWorkbench,
        Action<nint> executePlainTextPaste,
        Action togglePauseCapture,
        Action<long, nint> executeDirectClipPaste)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(toggleQuickPaste);
        ArgumentNullException.ThrowIfNull(toggleWorkbench);
        ArgumentNullException.ThrowIfNull(executePlainTextPaste);
        ArgumentNullException.ThrowIfNull(togglePauseCapture);
        ArgumentNullException.ThrowIfNull(executeDirectClipPaste);

        switch (decision.Kind)
        {
            case HotkeyDispatchKind.QuickPaste:
                toggleQuickPaste(decision.TargetHwnd, decision.TargetProcessName);
                break;

            case HotkeyDispatchKind.Workbench:
                toggleWorkbench(decision.TargetHwnd);
                break;

            case HotkeyDispatchKind.PlainTextPaste:
                executePlainTextPaste(decision.TargetHwnd);
                break;

            case HotkeyDispatchKind.PauseCapture:
                togglePauseCapture();
                break;

            case HotkeyDispatchKind.DirectClip:
                executeDirectClipPaste(decision.ClipId, decision.TargetHwnd);
                break;
        }
    }

    public static TrayLeftClickDecision DispatchTrayLeftClick(
        AppSettings? settings,
        IForegroundWindowService? foregroundWindowService,
        Action<nint, string?> toggleQuickPaste,
        Action<nint> toggleWorkbench,
        Action toggleTrayPopover)
    {
        ArgumentNullException.ThrowIfNull(toggleQuickPaste);
        ArgumentNullException.ThrowIfNull(toggleWorkbench);
        ArgumentNullException.ThrowIfNull(toggleTrayPopover);

        var decision = ResolveTrayLeftClick(settings, foregroundWindowService);
        switch (decision.Action)
        {
            case TrayLeftClickAction.OpenQuickPaste:
                toggleQuickPaste(decision.TargetHwnd, decision.TargetProcessName);
                break;

            case TrayLeftClickAction.OpenWorkbench:
                toggleWorkbench(decision.TargetHwnd);
                break;

            default:
                toggleTrayPopover();
                break;
        }

        return decision;
    }

    public static async Task<bool> PersistAutoRevertedLogLevelIfNeededAsync(
        ILoggingControlService loggingControl,
        IClipboardHistoryService historyService,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(loggingControl);
        ArgumentNullException.ThrowIfNull(historyService);

        if (loggingControl.EffectiveLevelSource != LogLevelSource.AutoReverted ||
            historyService.CurrentSettings.LogLevel < AppLogLevelOption.Debug)
        {
            return false;
        }

        await historyService.UpdateSettingsAsync(
            historyService.CurrentSettings with { LogLevel = AppLogLevelOption.Information },
            ct).ConfigureAwait(false);
        return true;
    }

    public static void ExecuteStopActiveHooksAndLanSync(
        IClipboardMonitor? clipboardMonitor,
        IGlobalHotkeyService? hotkeyService,
        ILanSyncService? lanSyncService,
        Action? detachLanEvents,
        ILoggingControlService? loggingControl,
        ILogger? logger = null,
        TimeSpan? lanStopTimeout = null,
        Action? clearSqlitePools = null)
    {
        try { clipboardMonitor?.Stop(); } catch { }
        try { hotkeyService?.UnregisterAll(); } catch { }
        try { detachLanEvents?.Invoke(); } catch { }

        if (lanSyncService is not null)
        {
            try
            {
                // Run StopAsync on a thread-pool task with bounded wait so ExclusiveAddressUse TCP/UDP ports
                // are released synchronously before spawning a restarted instance without UI-context deadlock.
                Task.Run(() => lanSyncService.StopAsync()).Wait(lanStopTimeout ?? TimeSpan.FromSeconds(3));
            }
            catch (AggregateException aggEx)
            {
                logger?.ShutdownLanStopFailed(aggEx.Flatten().InnerExceptions.FirstOrDefault() ?? aggEx);
            }
            catch (Exception ex)
            {
                logger?.ShutdownLanStopFailed(ex);
            }
        }

        try { (clearSqlitePools ?? SqliteConnection.ClearAllPools)(); } catch { }
        try { loggingControl?.Flush(); } catch { }
    }

    public static void ExecuteRestoreActiveHooksAndLanSync(
        AppSettings? currentSettings,
        IClipboardMonitor? clipboardMonitor,
        ILanSyncService? lanSyncService,
        Action? attachLanEvents,
        Action? syncAllGlobalHotkeys,
        Action? syncPerClipHotkeys)
    {
        try { attachLanEvents?.Invoke(); } catch { }

        if (currentSettings is { LanSyncEnabled: true } s && lanSyncService is not null)
        {
            _ = lanSyncService.StartAsync(s.LanSyncPort, s.LanSyncSharedKey, s.LanDeviceName);
        }

        syncAllGlobalHotkeys?.Invoke();
        syncPerClipHotkeys?.Invoke();
        clipboardMonitor?.Start();
    }

    public static bool ExecuteShutdownSequence(
        ref int shutdownCleanupCompletedFlag,
        CancellationTokenSource shutdownCts,
        Action? detachEvents,
        Action? stopActiveHooks,
        Action? disposeTrayAndCloseWindows,
        Action? disposeViewModels,
        Func<ServiceProvider?> takeServiceProvider,
        ILoggingControlService? loggingControl,
        IDisposable? ownedLoggingRuntime,
        IDisposable? hotkeyOrchestrator,
        ILogger? logger = null,
        Action? clearSqlitePools = null)
    {
        ArgumentNullException.ThrowIfNull(shutdownCts);
        ArgumentNullException.ThrowIfNull(takeServiceProvider);

        if (Interlocked.Exchange(ref shutdownCleanupCompletedFlag, 1) != 0)
        {
            return false;
        }

        logger?.ShutdownRequested();
        try { shutdownCts.Cancel(); } catch (ObjectDisposedException) { }

        try { detachEvents?.Invoke(); } catch { }
        try { stopActiveHooks?.Invoke(); } catch { }
        try { disposeTrayAndCloseWindows?.Invoke(); } catch { }
        try { disposeViewModels?.Invoke(); } catch { }

        var sp = takeServiceProvider();
        var disposeErr = ProcessRestartHelper.DisposeServiceProviderSafely(sp);
        if (disposeErr is not null)
        {
            logger?.ShutdownLanStopFailed(disposeErr);
        }

        try { (clearSqlitePools ?? SqliteConnection.ClearAllPools)(); } catch { }
        try { loggingControl?.Flush(); } catch { }
        try { ownedLoggingRuntime?.Dispose(); } catch { }
        try { hotkeyOrchestrator?.Dispose(); } catch { }
        try { shutdownCts.Dispose(); } catch { }

        return true;
    }

    private static Task DelayAsync(TimeSpan delay, TimeProvider? timeProvider, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        return timeProvider is not null
            ? Task.Delay(delay, timeProvider, ct)
            : Task.Delay(delay, ct);
    }
}
