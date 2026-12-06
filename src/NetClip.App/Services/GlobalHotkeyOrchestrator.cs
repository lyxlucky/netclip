using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Services;

public enum HotkeyDispatchKind
{
    Unknown = 0,
    QuickPaste = 1,
    Workbench = 2,
    PlainTextPaste = 3,
    PauseCapture = 4,
    DirectClip = 5
}

public sealed record HotkeyDispatchDecision(
    HotkeyDispatchKind Kind,
    nint TargetHwnd,
    string? TargetProcessName,
    long ClipId = 0);

/// <summary>
/// Coordinates global hotkey registration/unregistration, per-clip shortcut synchronization,
/// conflict snapshot caching, and named hotkey dispatch routing.
/// </summary>
public sealed class GlobalHotkeyOrchestrator : IDisposable
{
    private readonly IGlobalHotkeyService _hotkeyService;
    private readonly IClipboardHistoryService _historyService;
    private readonly IForegroundWindowService _foregroundWindowService;
    private readonly IClipboardGateway _clipboardGateway;
    private readonly PasteExecutionCoordinator _pasteCoordinator;
    private readonly ILogger<GlobalHotkeyOrchestrator> _logger;

    private readonly SemaphoreSlim _hotkeySyncGate = new(1, 1);
    private readonly object _hotkeyStateLock = new();
    private GlobalHotkeySyncSnapshot _lastSnapshot = new(false, false, false, false);
    private readonly Dictionary<string, HotkeyRegistrationResult> _lastResults = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disabledActions = new(StringComparer.Ordinal);
    private bool _disposed;

    public GlobalHotkeyOrchestrator(
        IGlobalHotkeyService hotkeyService,
        IClipboardHistoryService historyService,
        IForegroundWindowService foregroundWindowService,
        IClipboardGateway clipboardGateway,
        PasteExecutionCoordinator pasteCoordinator,
        ILogger<GlobalHotkeyOrchestrator>? logger = null)
    {
        _hotkeyService = hotkeyService ?? throw new ArgumentNullException(nameof(hotkeyService));
        _historyService = historyService ?? throw new ArgumentNullException(nameof(historyService));
        _foregroundWindowService = foregroundWindowService ?? throw new ArgumentNullException(nameof(foregroundWindowService));
        _clipboardGateway = clipboardGateway ?? throw new ArgumentNullException(nameof(clipboardGateway));
        _pasteCoordinator = pasteCoordinator ?? throw new ArgumentNullException(nameof(pasteCoordinator));
        _logger = logger ?? NullLogger<GlobalHotkeyOrchestrator>.Instance;
    }

    public GlobalHotkeySyncSnapshot GetSnapshot()
    {
        lock (_hotkeyStateLock)
        {
            return _lastSnapshot;
        }
    }

    public int GetActiveConflictCount()
    {
        var snapshot = GetSnapshot();
        return (snapshot.PrimaryConflict ? 1 : 0)
            + (snapshot.WorkbenchConflict ? 1 : 0)
            + (snapshot.PlainTextConflict ? 1 : 0)
            + (snapshot.PauseCaptureConflict ? 1 : 0);
    }

    public void ReplayCachedStatus(
        Action<string, HotkeyRegistrationResult> reportRegistration,
        Action<string> reportDisabled)
    {
        ArgumentNullException.ThrowIfNull(reportRegistration);
        ArgumentNullException.ThrowIfNull(reportDisabled);

        KeyValuePair<string, HotkeyRegistrationResult>[] resultsCopy;
        string[] disabledCopy;
        lock (_hotkeyStateLock)
        {
            resultsCopy = _lastResults.ToArray();
            disabledCopy = _disabledActions.ToArray();
        }

        foreach (var (actionId, regResult) in resultsCopy)
        {
            reportRegistration(actionId, regResult);
        }

        foreach (var disabledAction in disabledCopy)
        {
            reportDisabled(disabledAction);
        }
    }

    public async Task<GlobalHotkeySyncSnapshot> SyncAllGlobalHotkeysAsync(
        Action<string, HotkeyRegistrationResult>? onActionRegistered = null,
        Action<string>? onActionDisabled = null,
        Action<GlobalHotkeySyncSnapshot>? onSnapshotUpdated = null,
        CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return new GlobalHotkeySyncSnapshot(false, false, false, false);
        }

        var acquired = false;
        try
        {
            await _hotkeySyncGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            var s = _historyService.CurrentSettings;

            var primaryConflict = RegisterOrUnregister(
                HotkeyActionIds.QuickPaste,
                s.HotkeyModifiers,
                s.HotkeyKey,
                onActionRegistered,
                onActionDisabled);
            var workbenchConflict = RegisterOrUnregister(
                HotkeyActionIds.Workbench,
                s.WorkbenchHotkeyModifiers,
                s.WorkbenchHotkeyKey,
                onActionRegistered,
                onActionDisabled);
            var plainTextConflict = RegisterOrUnregister(
                HotkeyActionIds.PlainTextPaste,
                s.PlainTextPasteHotkeyModifiers,
                s.PlainTextPasteHotkeyKey,
                onActionRegistered,
                onActionDisabled);
            var pauseConflict = RegisterOrUnregister(
                HotkeyActionIds.PauseCapture,
                s.PauseCaptureHotkeyModifiers,
                s.PauseCaptureHotkeyKey,
                onActionRegistered,
                onActionDisabled);

            var snapshot = new GlobalHotkeySyncSnapshot(primaryConflict, workbenchConflict, plainTextConflict, pauseConflict);
            lock (_hotkeyStateLock)
            {
                _lastSnapshot = snapshot;
            }

            onSnapshotUpdated?.Invoke(snapshot);
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            return new GlobalHotkeySyncSnapshot(false, false, false, false);
        }
        catch (ObjectDisposedException)
        {
            return new GlobalHotkeySyncSnapshot(false, false, false, false);
        }
        finally
        {
            if (acquired)
            {
                try { _hotkeySyncGate.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async Task SyncPerClipHotkeysAsync(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return;
        }

        var acquired = false;
        try
        {
            await _hotkeySyncGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            _hotkeyService.UnregisterByPrefix(HotkeyActionIds.ClipPrefix);
            var boundEntries = await _historyService.GetEntriesWithHotkeysAsync(ct).ConfigureAwait(false);
            foreach (var entry in boundEntries)
            {
                if (HotkeyParser.TryParseGesture(entry.HotkeyGesture, out var mods, out var key))
                {
                    _ = _hotkeyService.RegisterNamed(HotkeyActionIds.ForClip(entry.Id), mods, key);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (acquired)
            {
                try { _hotkeySyncGate.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public HotkeyDispatchDecision ResolveNamedHotkeyDispatch(HotkeyPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var prevHwnd = _foregroundWindowService.CaptureForegroundWindow();
        if (prevHwnd == nint.Zero)
        {
            prevHwnd = _foregroundWindowService.GetLastExternalForegroundWindow();
        }

        var procName = _foregroundWindowService.GetProcessNameForWindow(prevHwnd);
        _logger.HotkeyActionDispatched(e.ActionId, procName ?? "(none)");

        if (string.Equals(e.ActionId, HotkeyActionIds.QuickPaste, StringComparison.Ordinal))
        {
            return new HotkeyDispatchDecision(HotkeyDispatchKind.QuickPaste, prevHwnd, procName);
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.Workbench, StringComparison.Ordinal))
        {
            return new HotkeyDispatchDecision(HotkeyDispatchKind.Workbench, prevHwnd, procName);
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.PlainTextPaste, StringComparison.Ordinal))
        {
            return new HotkeyDispatchDecision(HotkeyDispatchKind.PlainTextPaste, prevHwnd, procName);
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.PauseCapture, StringComparison.Ordinal))
        {
            return new HotkeyDispatchDecision(HotkeyDispatchKind.PauseCapture, prevHwnd, procName);
        }

        if (HotkeyActionIds.TryParseClipId(e.ActionId, out var clipId))
        {
            return new HotkeyDispatchDecision(HotkeyDispatchKind.DirectClip, prevHwnd, procName, clipId);
        }

        return new HotkeyDispatchDecision(HotkeyDispatchKind.Unknown, prevHwnd, procName);
    }

    public async Task<bool> ExecutePlainTextGlobalPasteAsync(nint targetHwnd, CancellationToken ct = default)
    {
        try
        {
            var payload = await _clipboardGateway.ReadAsync(ct).ConfigureAwait(false);
            var plainText = payload?.ContentType == ClipboardContentType.Files
                ? string.Join('\n', payload.FilePaths)
                : payload?.TextContent;
            if (string.IsNullOrEmpty(plainText))
            {
                return false;
            }

            await _pasteCoordinator.PasteTransientTextToTargetAsync(plainText, targetHwnd, allowAutoPaste: true, ct: ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.GlobalPlainTextPasteFailed(ex);
            return false;
        }
    }

    public async Task<bool> ExecuteDirectClipHotkeyPasteAsync(long clipId, nint targetHwnd, CancellationToken ct = default)
    {
        try
        {
            var entry = await _historyService.GetByIdAsync(clipId, ct).ConfigureAwait(false);
            if (entry is null)
            {
                return false;
            }

            await _pasteCoordinator.PasteEntryToTargetAsync(entry, targetHwnd, allowAutoPaste: true, ct: ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.DirectClipHotkeyPasteFailed(ex, clipId);
            return false;
        }
    }

    private bool RegisterOrUnregister(
        string actionId,
        HotkeyModifiers modifiers,
        string key,
        Action<string, HotkeyRegistrationResult>? onActionRegistered,
        Action<string>? onActionDisabled)
    {
        if (modifiers != HotkeyModifiers.None && !string.IsNullOrWhiteSpace(key))
        {
            var res = _hotkeyService.RegisterNamed(actionId, modifiers, key);
            var isConflict = !res.Success && _hotkeyService is not NoOpGlobalHotkeyService;
            lock (_hotkeyStateLock)
            {
                _disabledActions.Remove(actionId);
                _lastResults[actionId] = res;
            }

            onActionRegistered?.Invoke(actionId, res);
            return isConflict;
        }

        _hotkeyService.UnregisterNamed(actionId);
        lock (_hotkeyStateLock)
        {
            _lastResults.Remove(actionId);
            _disabledActions.Add(actionId);
        }

        onActionDisabled?.Invoke(actionId);
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _hotkeySyncGate.Dispose(); } catch (ObjectDisposedException) { }
    }
}
