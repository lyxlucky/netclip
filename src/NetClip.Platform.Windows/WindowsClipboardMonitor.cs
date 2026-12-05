using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsClipboardMonitor : IClipboardMonitor
{
    private const int DebounceMilliseconds = 90;

    private readonly WindowsMessageWindow _messageWindow;
    private readonly Func<uint, bool>? _isSelfWrittenSequence;
    private readonly object _gate = new();
    private readonly Timer _debounceTimer;
    private uint _lastObservedSequenceNumber;
    private bool _hasObservedSequence;
    private bool _isStarted;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public WindowsClipboardMonitor(
        WindowsMessageWindow messageWindow,
        Func<uint, bool>? isSelfWrittenSequence = null)
    {
        _messageWindow = messageWindow;
        _isSelfWrittenSequence = isSelfWrittenSequence;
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

        var added = _messageWindow.Invoke(hwnd => Win32Api.AddClipboardFormatListener(hwnd));
        if (!added)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                try
                {
                    _messageWindow.Invoke(hwnd => Win32Api.RemoveClipboardFormatListener(hwnd));
                }
                catch (ObjectDisposedException)
                {
                }
                return;
            }

            _isStarted = true;
        }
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
