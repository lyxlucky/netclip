using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsClipboardMonitor : IClipboardMonitor
{
    private const int DebounceMilliseconds = 90;

    private readonly WindowsMessageWindow _messageWindow;
    private readonly Func<uint, bool>? _isSelfWrittenSequence;
    private readonly ILogger<WindowsClipboardMonitor> _logger;
    private readonly object _gate = new();
    private readonly Timer _debounceTimer;
    private uint _lastObservedSequenceNumber;
    private bool _hasObservedSequence;
    private bool _isStarted;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public WindowsClipboardMonitor(
        WindowsMessageWindow messageWindow,
        Func<uint, bool>? isSelfWrittenSequence = null,
        ILogger<WindowsClipboardMonitor>? logger = null)
    {
        _messageWindow = messageWindow;
        _isSelfWrittenSequence = isSelfWrittenSequence;
        _logger = logger ?? NullLogger<WindowsClipboardMonitor>.Instance;
        _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
        _messageWindow.ClipboardUpdated += OnRawClipboardUpdated;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _isStarted)
            {
                return;
            }
        }

        var (added, hwnd, win32Error) = _messageWindow.Invoke(h =>
        {
            var ok = Win32Api.AddClipboardFormatListener(h);
            return (ok, h, ok ? 0 : Marshal.GetLastWin32Error());
        });
        if (!added)
        {
            _logger.AddClipboardFormatListenerFailed(hwnd, win32Error);
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                try
                {
                    _messageWindow.Invoke(h => Win32Api.RemoveClipboardFormatListener(h));
                }
                catch (ObjectDisposedException)
                {
                }
                return;
            }

            _isStarted = true;
        }

        _logger.ClipboardMonitorStarted(hwnd);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_isStarted)
            {
                return;
            }

            _isStarted = false;
            if (!_disposed)
            {
                _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        try
        {
            _messageWindow.Invoke(hwnd => Win32Api.RemoveClipboardFormatListener(hwnd));
        }
        catch (ObjectDisposedException)
        {
        }

        _logger.ClipboardMonitorStopped();
    }

    private void OnRawClipboardUpdated(object? sender, EventArgs e)
    {
        var seq = Win32Api.GetClipboardSequenceNumber();
        if (_isSelfWrittenSequence is not null && _isSelfWrittenSequence(seq))
        {
            lock (_gate)
            {
                _lastObservedSequenceNumber = seq;
                _hasObservedSequence = true;
            }

            _logger.ClipboardSelfWriteSkipped(seq);
            return;
        }

        lock (_gate)
        {
            if (!_isStarted || _disposed)
            {
                return;
            }

            if (_hasObservedSequence && seq != 0 && seq == _lastObservedSequenceNumber)
            {
                _logger.ClipboardDuplicateSeqSkipped(seq);
                return;
            }

            _lastObservedSequenceNumber = seq;
            _hasObservedSequence = true;
            _debounceTimer.Change(DebounceMilliseconds, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        lock (_gate)
        {
            if (!_isStarted || _disposed)
            {
                return;
            }
        }

        ClipboardChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _messageWindow.ClipboardUpdated -= OnRawClipboardUpdated;
        Stop();

        lock (_gate)
        {
            _debounceTimer.Dispose();
        }
    }
}
