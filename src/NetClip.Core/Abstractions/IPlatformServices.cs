using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public readonly record struct ScreenPoint(int X, int Y);

public readonly record struct ScreenRect(int X, int Y, int Width, int Height);

public sealed record PasteExecutionResult(
    bool Succeeded,
    bool BlockedByElevation = false,
    string? TargetProcessName = null,
    PasteShortcutStyle UsedShortcut = PasteShortcutStyle.CtrlV);

public interface IClipboardMonitor : IDisposable
{
    event EventHandler? ClipboardChanged;
    void Start();
    void Stop();
}

public interface IClipboardGateway
{
    Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default);
    Task<bool> WriteAsync(
        ClipboardEntry entry,
        byte[]? imageBytes = null,
        CancellationToken ct = default);

    Task<bool> WriteAsync(
        ClipboardEntry entry,
        byte[]? imageBytes,
        IReadOnlyList<ClipboardFormatData>? richFormats,
        bool asPlainText,
        CancellationToken ct = default)
        => WriteAsync(entry, imageBytes, ct);
}

public interface IRichClipboardFormatService
{
    IReadOnlyList<ClipboardFormatData> ReadRichFormats();
    bool TryWriteTextWithRichFormats(string plainText, IReadOnlyList<ClipboardFormatData> formats);
}

public sealed class NullRichClipboardFormatService : IRichClipboardFormatService
{
    public static NullRichClipboardFormatService Instance { get; } = new();

    private NullRichClipboardFormatService()
    {
    }

    public IReadOnlyList<ClipboardFormatData> ReadRichFormats() => Array.Empty<ClipboardFormatData>();
    public bool TryWriteTextWithRichFormats(string plainText, IReadOnlyList<ClipboardFormatData> formats) => false;
}

public interface IClipboardPrivacyInspector
{
    bool ShouldIgnoreCurrentClipboard(out string? reason);
}

public sealed class NullClipboardPrivacyInspector : IClipboardPrivacyInspector
{
    public static NullClipboardPrivacyInspector Instance { get; } = new();

    private NullClipboardPrivacyInspector()
    {
    }

    public bool ShouldIgnoreCurrentClipboard(out string? reason)
    {
        reason = null;
        return false;
    }
}

public sealed record HotkeyRegistrationResult(bool Success, string? ErrorMessage = null);

public sealed record GlobalHotkeySyncSnapshot(
    bool PrimaryConflict,
    bool WorkbenchConflict,
    bool PlainTextConflict,
    bool PauseCaptureConflict)
{
    public int ConflictCount =>
        (PrimaryConflict ? 1 : 0) +
        (WorkbenchConflict ? 1 : 0) +
        (PlainTextConflict ? 1 : 0) +
        (PauseCaptureConflict ? 1 : 0);

    public bool HasAnyConflict => ConflictCount > 0;
}

public sealed class HotkeyPressedEventArgs : EventArgs
{
    public string ActionId { get; }
    public HotkeyPressedEventArgs(string actionId) => ActionId = actionId;
}

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler? HotkeyPressed;
    event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed
    {
        add { }
        remove { }
    }

    HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key);
    HotkeyRegistrationResult RegisterNamed(string actionId, HotkeyModifiers modifiers, string key)
        => new(false, Loc.T(LKeys.Core_Hotkey_PlatformUnsupported));
    void Unregister();
    void UnregisterNamed(string actionId) { }
    void UnregisterByPrefix(string prefix) { }
    void UnregisterAll() => Unregister();
}

public interface IForegroundWindowService
{
    nint CaptureForegroundWindow();
    nint GetLastExternalForegroundWindow() => CaptureForegroundWindow();
    string? GetForegroundProcessName();
    string? GetProcessNameForWindow(nint windowHandle) => GetForegroundProcessName();
    ScreenPoint? TryGetCaretScreenPosition(nint targetWindowHandle) => null;
    ScreenPoint? TryGetCursorScreenPosition() => null;
    ScreenPoint? TryGetWindowCenterScreenPosition(nint targetWindowHandle) => null;
    ScreenRect? TryGetTaskbarScreenBounds() => null;
    Task SendCopyShortcutAsync(CancellationToken ct = default) => Task.CompletedTask;
    Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default);
    async Task<PasteExecutionResult> RestoreAndPasteAsync(
        nint targetWindowHandle,
        PasteShortcutStyle shortcut,
        int delayMs = AppSettings.DefaultPasteDelayMs,
        CancellationToken ct = default)
    {
        await RestoreAndPasteAsync(targetWindowHandle, ct).ConfigureAwait(false);
        return new PasteExecutionResult(true, false, GetProcessNameForWindow(targetWindowHandle), shortcut);
    }

    void BringWindowToFront(nint windowHandle);
    void TryEnableRoundedGlassWindow(nint windowHandle);
    void SetWindowCloaked(nint windowHandle, bool cloaked) { }
    void FlushDesktopComposition() { }
    bool IsAnimationsEnabled() => true;
}

public enum StartupRegistrationState
{
    Disabled = 0,
    Enabled = 1,
    DisabledByTaskManager = 2,
    PathMismatch = 3,
    Unsupported = 4
}

public interface IStartupRegistrationService
{
    bool SetLaunchAtStartup(bool enabled, string? executablePath = null);
    bool SetLaunchAtStartup(bool enabled, bool startMinimized, string? executablePath = null)
        => SetLaunchAtStartup(enabled, executablePath);
    StartupRegistrationState GetStartupState(string? executablePath = null) => StartupRegistrationState.Disabled;
}
