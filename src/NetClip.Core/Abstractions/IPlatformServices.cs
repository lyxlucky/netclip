using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IClipboardMonitor : IDisposable
{
    event EventHandler? ClipboardChanged;
    void Start();
    void Stop();
}

public interface IClipboardGateway
{
    Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default);
    Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default);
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
    Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default);
    void BringWindowToFront(nint windowHandle);
    void TryEnableRoundedGlassWindow(nint windowHandle);
}

public interface IStartupRegistrationService
{
    bool SetLaunchAtStartup(bool enabled, string? executablePath = null);
}
