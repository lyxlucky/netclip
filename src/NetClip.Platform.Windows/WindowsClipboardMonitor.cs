using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsClipboardMonitor : IClipboardMonitor
{
    private const int DebounceMilliseconds = 90;

    private readonly WindowsMessageWindow _messageWindow;
    private readonly Timer _debounceTimer;
    private bool _isStarted;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public WindowsClipboardMonitor(WindowsMessageWindow messageWindow)
    {
        _messageWindow = messageWindow;
        _debounceTimer = new Timer(_ => ClipboardChanged?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, Timeout.Infinite);
        _messageWindow.ClipboardUpdated += OnRawClipboardUpdated;
    }

    public void Start()
    {
        if (_disposed || _isStarted)
        {
            return;
        }

        _messageWindow.Invoke(hwnd => Win32Api.AddClipboardFormatListener(hwnd));
        _isStarted = true;
    }

    public void Stop()
    {
        if (!_isStarted)
        {
            return;
        }

        _isStarted = false;
        _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        try
        {
            _messageWindow.Invoke(hwnd => Win32Api.RemoveClipboardFormatListener(hwnd));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnRawClipboardUpdated(object? sender, EventArgs e)
    {
        if (!_isStarted || _disposed)
        {
            return;
        }

        _debounceTimer.Change(DebounceMilliseconds, Timeout.Infinite);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _messageWindow.ClipboardUpdated -= OnRawClipboardUpdated;
        Stop();
        _debounceTimer.Dispose();
    }
}
