using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Hosts a lightweight Win32 HWND_MESSAGE window on a dedicated STA background thread
/// to receive WM_CLIPBOARDUPDATE and WM_HOTKEY notifications cleanly without WinForms.
/// </summary>
public sealed class WindowsMessageWindow : IDisposable, IWindowsHotkeyWindow
{
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly object _stateGate = new();
    private readonly ConcurrentQueue<Action<Exception?>> _pendingActions = new();
    private readonly string _className = $"NetClipMessageWindow_{Guid.NewGuid():N}";
    private readonly ILogger<WindowsMessageWindow> _logger;
    private readonly Thread _thread;
    private Win32Api.WndProcDelegate? _wndProcDelegate;
    private Exception? _initException;
    private nint _hwnd;
    private bool _disposed;

    public event EventHandler? ClipboardUpdated;
    public event EventHandler<int>? HotkeyTriggered;

    public nint Handle
    {
        get
        {
            lock (_stateGate)
            {
                return _hwnd;
            }
        }
    }

    public WindowsMessageWindow(ILogger<WindowsMessageWindow>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsMessageWindow>.Instance;
        _thread = new Thread(MessageLoop)
        {
            Name = "NetClip.Win32MessagePump",
            IsBackground = true
        };
        if (OperatingSystem.IsWindows())
        {
            _thread.SetApartmentState(ApartmentState.STA);
        }

        _thread.Start();
        _ready.Wait();
        if (_initException is not null)
        {
            _logger.MessageWindowInitFailed(_initException);
            throw new InvalidOperationException("Failed to initialize Windows message-only window.", _initException);
        }
    }

    public T Invoke<T>(Func<nint, T> action)
    {
        nint targetHwnd;
        lock (_stateGate)
        {
            if (_disposed || _hwnd == 0)
            {
                throw new ObjectDisposedException(nameof(WindowsMessageWindow));
            }

            targetHwnd = _hwnd;
            if (Thread.CurrentThread.ManagedThreadId == _thread.ManagedThreadId)
            {
                return action(targetHwnd);
            }
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool posted;
        lock (_stateGate)
        {
            if (_disposed || _hwnd == 0)
            {
                throw new ObjectDisposedException(nameof(WindowsMessageWindow));
            }

            targetHwnd = _hwnd;
            _pendingActions.Enqueue(shutdownError =>
            {
                if (shutdownError is not null)
                {
                    tcs.TrySetException(shutdownError);
                    return;
                }

                try
                {
                    tcs.TrySetResult(action(targetHwnd));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            posted = Win32Api.PostMessageW(targetHwnd, Win32Api.WM_APP_INVOKE, 0, 0);
        }

        if (!posted)
        {
            var err = Marshal.GetLastWin32Error();
            _logger.MessageWindowPostFailed(targetHwnd, err);
            var disposedErr = new ObjectDisposedException(nameof(WindowsMessageWindow));
            tcs.TrySetException(disposedErr);
        }

        return tcs.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action<nint> action)
    {
        Invoke(hwnd =>
        {
            action(hwnd);
            return true;
        });
    }

    private void MessageLoop()
    {
        nint hInstance = Win32Api.GetModuleHandleW(null);
        _wndProcDelegate = WndProc;
        var classRegistered = false;

        try
        {
            var wc = new Win32Api.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Api.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = hInstance,
                lpszClassName = _className
            };

            if (Win32Api.RegisterClassExW(ref wc) == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed with error {Marshal.GetLastWin32Error()}.");
            }

            classRegistered = true;

            var hwnd = Win32Api.CreateWindowExW(
                0,
                _className,
                "NetClipMessageWindow",
                0,
                0, 0, 0, 0,
                Win32Api.HWND_MESSAGE,
                0,
                hInstance,
                0);

            if (hwnd == 0)
            {
                throw new InvalidOperationException($"CreateWindowExW failed with error {Marshal.GetLastWin32Error()}.");
            }

            lock (_stateGate)
            {
                _hwnd = hwnd;
            }

            _logger.MessageWindowInitialized(hwnd, Environment.CurrentManagedThreadId);
        }
        catch (Exception ex)
        {
            if (classRegistered)
            {
                Win32Api.UnregisterClassW(_className, hInstance);
            }

            _initException = ex;
            _ready.Set();
            return;
        }

        _ready.Set();

        try
        {
            while (Win32Api.GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                Win32Api.TranslateMessage(ref msg);
                Win32Api.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            nint remainingHwnd;
            lock (_stateGate)
            {
                _disposed = true;
                remainingHwnd = _hwnd;
                _hwnd = 0;
            }

            // Fault any pending Invoke<T> callers so they never deadlock on shutdown
            var disposedEx = new ObjectDisposedException(nameof(WindowsMessageWindow));
            var faultedCount = 0;
            while (_pendingActions.TryDequeue(out var pending))
            {
                pending(disposedEx);
                faultedCount++;
            }

            _logger.MessageWindowExited(faultedCount);

            if (remainingHwnd != 0 && Win32Api.IsWindow(remainingHwnd))
            {
                Win32Api.DestroyWindow(remainingHwnd);
            }

            if (classRegistered)
            {
                Win32Api.UnregisterClassW(_className, hInstance);
            }
        }
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case Win32Api.WM_APP_INVOKE:
                    while (_pendingActions.TryDequeue(out var action))
                    {
                        action(null);
                    }
                    return 0;

                case Win32Api.WM_CLIPBOARDUPDATE:
                    ClipboardUpdated?.Invoke(this, EventArgs.Empty);
                    return 0;

                case Win32Api.WM_HOTKEY:
                    HotkeyTriggered?.Invoke(this, unchecked((int)wParam));
                    return 0;

                case Win32Api.WM_CLOSE:
                    Win32Api.DestroyWindow(hWnd);
                    return 0;

                case Win32Api.WM_DESTROY:
                    lock (_stateGate)
                    {
                        _hwnd = 0;
                    }
                    Win32Api.PostQuitMessage(0);
                    return 0;

                default:
                    return Win32Api.DefWindowProcW(hWnd, msg, wParam, lParam);
            }
        }
        catch (Exception ex)
        {
            // Never let managed exceptions escape across the native Win32 WndProc boundary
            _logger.WndProcExceptionCaught(ex, msg);
            return 0;
        }
    }

    public void Dispose()
    {
        nint hwndToClose;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            hwndToClose = _hwnd;
        }

        if (hwndToClose != 0)
        {
            Win32Api.PostMessageW(hwndToClose, Win32Api.WM_CLOSE, 0, 0);
            if (Thread.CurrentThread.ManagedThreadId != _thread.ManagedThreadId)
            {
                _thread.Join(TimeSpan.FromSeconds(2));
            }
        }

        var disposedEx = new ObjectDisposedException(nameof(WindowsMessageWindow));
        while (_pendingActions.TryDequeue(out var pending))
        {
            pending(disposedEx);
        }

        _ready.Dispose();
    }
}
