using NetClip.Core.Abstractions;
using NetClip.Core.Localization;

namespace NetClip.App.Services;

/// <summary>
/// Cross-platform fallback monitor for macOS/Linux when native event hooks are unavailable.
/// </summary>
public sealed class PollingClipboardMonitor : IClipboardMonitor
{
    private readonly TimeSpan _interval;
    private Timer? _timer;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public PollingClipboardMonitor(TimeSpan? interval = null)
    {
        _interval = interval ?? TimeSpan.FromMilliseconds(600);
    }

    public void Start()
    {
        if (_disposed || _timer is not null)
        {
            return;
        }

        _timer = new Timer(_ => ClipboardChanged?.Invoke(this, EventArgs.Empty), null, _interval, _interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}

public sealed class NoOpGlobalHotkeyService : IGlobalHotkeyService
{
    public event EventHandler? HotkeyPressed
    {
        add { }
        remove { }
    }

    public HotkeyRegistrationResult Register(Core.Models.HotkeyModifiers modifiers, string key)
        => new(false, Loc.T(LKeys.App_Fallback_PlatformNoGlobalHotkey));

    public void Unregister() { }
    public void Dispose() { }
}

public sealed class NoOpForegroundWindowService : IForegroundWindowService
{
    public nint CaptureForegroundWindow() => 0;
    public string? GetForegroundProcessName() => null;
    public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
    public void BringWindowToFront(nint windowHandle) { }
    public void TryEnableRoundedGlassWindow(nint windowHandle) { }
}

public sealed class NoOpStartupRegistrationService : IStartupRegistrationService
{
    public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => false;
    public StartupRegistrationState GetStartupState(string? executablePath = null) => StartupRegistrationState.Unsupported;
}
