using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsClipboardMonitor : IClipboardMonitor
{
    private const int DebounceMilliseconds = 90;

    private readonly IWindowsClipboardMonitorWindow? _messageWindow;
    private readonly IWindowsClipboardListenerNative _listenerNative;
    private readonly Func<uint, bool>? _isSelfWrittenSequence;
    private readonly Func<uint> _getClipboardSequenceNumber;
    private readonly ILogger<WindowsClipboardMonitor> _logger;
    private readonly object _gate = new();
    private readonly ITimer _debounceTimer;
    private uint _lastObservedSequenceNumber;
    private bool _hasObservedSequence;
    private bool _isStarted;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public WindowsClipboardMonitor(
        WindowsMessageWindow messageWindow,
        Func<uint, bool>? isSelfWrittenSequence = null,
        ILogger<WindowsClipboardMonitor>? logger = null)
        : this(
            messageWindow ?? throw new ArgumentNullException(nameof(messageWindow)),
            isSelfWrittenSequence,
            Win32Api.GetClipboardSequenceNumber,
            TimeProvider.System,
            logger,
            Win32ClipboardListenerNative.Instance)
    {
    }

    internal WindowsClipboardMonitor(
        IWindowsClipboardMonitorWindow? messageWindow,
        Func<uint, bool>? isSelfWrittenSequence,
        Func<uint> getClipboardSequenceNumber,
        TimeProvider timeProvider,
        ILogger<WindowsClipboardMonitor>? logger = null,
        IWindowsClipboardListenerNative? listenerNative = null)
    {
        _messageWindow = messageWindow;
        _listenerNative = listenerNative ?? Win32ClipboardListenerNative.Instance;
        _isSelfWrittenSequence = isSelfWrittenSequence;
        _getClipboardSequenceNumber = getClipboardSequenceNumber ?? throw new ArgumentNullException(nameof(getClipboardSequenceNumber));
        _logger = logger ?? NullLogger<WindowsClipboardMonitor>.Instance;
        _debounceTimer = (timeProvider ?? TimeProvider.System).CreateTimer(
            OnDebounceElapsed,
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        if (_messageWindow is not null)
        {
            _messageWindow.ClipboardUpdated += OnRawClipboardUpdated;
        }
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

        if (_messageWindow is null)
        {
            lock (_gate)
            {
                if (_disposed || _isStarted)
                {
                    return;
                }

                _isStarted = true;
            }

            return;
        }

        var (added, hwnd, win32Error) = _messageWindow.Invoke(h =>
        {
            var ok = _listenerNative.AddClipboardFormatListener(h, out var err);
            return (ok, h, err);
        });
        if (!added)
        {
            _logger.AddClipboardFormatListenerFailed(hwnd, win32Error);
            return;
        }

        var disposedWhileStarting = false;
        lock (_gate)
        {
            if (_disposed)
            {
                disposedWhileStarting = true;
            }
            else
            {
                _isStarted = true;
            }
        }

        if (disposedWhileStarting)
        {
            try
            {
                _messageWindow.Invoke(h => _listenerNative.RemoveClipboardFormatListener(h));
            }
            catch (ObjectDisposedException)
            {
            }

            return;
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
                _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        if (_messageWindow is not null)
        {
            try
            {
                _messageWindow.Invoke(hwnd => _listenerNative.RemoveClipboardFormatListener(hwnd));
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _logger.ClipboardMonitorStopped();
    }

    internal void TriggerRawClipboardUpdateForTest() => OnRawClipboardUpdated(null, EventArgs.Empty);

    private void OnRawClipboardUpdated(object? sender, EventArgs e)
    {
        var seq = _getClipboardSequenceNumber();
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
            _debounceTimer.Change(TimeSpan.FromMilliseconds(DebounceMilliseconds), Timeout.InfiniteTimeSpan);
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

        if (_messageWindow is not null)
        {
            _messageWindow.ClipboardUpdated -= OnRawClipboardUpdated;
        }

        Stop();

        lock (_gate)
        {
            _debounceTimer.Dispose();
        }
    }
}
