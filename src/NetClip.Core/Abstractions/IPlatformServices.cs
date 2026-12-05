using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public readonly record struct ScreenPoint(int X, int Y);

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

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler? HotkeyPressed;
    HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key);
    void Unregister();
}

public interface IForegroundWindowService
{
    nint CaptureForegroundWindow();
    string? GetForegroundProcessName();
    string? GetProcessNameForWindow(nint windowHandle) => GetForegroundProcessName();
    ScreenPoint? TryGetCaretScreenPosition(nint targetWindowHandle) => null;
    ScreenPoint? TryGetCursorScreenPosition() => null;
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
}

public interface IStartupRegistrationService
{
    bool SetLaunchAtStartup(bool enabled, string? executablePath = null);
}
