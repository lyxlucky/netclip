using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Hosts a lightweight Win32 HWND_MESSAGE window on a dedicated background thread
/// to receive WM_CLIPBOARDUPDATE and WM_HOTKEY notifications cleanly without WinForms.
/// </summary>
public sealed class WindowsMessageWindow : IDisposable
{
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ConcurrentQueue<Action> _pendingActions = new();
    private readonly string _className = $"NetClipMessageWindow_{Guid.NewGuid():N}";
    private readonly Thread _thread;
    private Win32Api.WndProcDelegate? _wndProcDelegate;
    private Exception? _initException;
    private nint _hwnd;
    private volatile bool _disposed;

    public event EventHandler? ClipboardUpdated;
    public event EventHandler<int>? HotkeyTriggered;

    public nint Handle => _hwnd;

    public WindowsMessageWindow()
    {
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
            throw new InvalidOperationException("Failed to initialize Windows message-only window.", _initException);
        }
    }

    public T Invoke<T>(Func<nint, T> action)
    {
        if (_disposed || _hwnd == 0)
        {
            throw new ObjectDisposedException(nameof(WindowsMessageWindow));
        }

        if (Thread.CurrentThread.ManagedThreadId == _thread.ManagedThreadId)
        {
            return action(_hwnd);
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingActions.Enqueue(() =>
        {
            try
            {
                tcs.SetResult(action(_hwnd));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        Win32Api.PostMessageW(_hwnd, Win32Api.WM_APP_INVOKE, 0, 0);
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

            _hwnd = Win32Api.CreateWindowExW(
                0,
                _className,
                "NetClipMessageWindow",
                0,
                0, 0, 0, 0,
                Win32Api.HWND_MESSAGE,
                0,
                hInstance,
                0);

            if (_hwnd == 0)
            {
                throw new InvalidOperationException($"CreateWindowExW failed with error {Marshal.GetLastWin32Error()}.");
            }
        }
        catch (Exception ex)
        {
            _initException = ex;
            _ready.Set();
            return;
        }

        _ready.Set();

        while (Win32Api.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            Win32Api.TranslateMessage(ref msg);
            Win32Api.DispatchMessageW(ref msg);
        }

        Win32Api.UnregisterClassW(_className, hInstance);
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32Api.WM_APP_INVOKE:
                while (_pendingActions.TryDequeue(out var action))
                {
                    action();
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
                Win32Api.PostQuitMessage(0);
                return 0;

            default:
                return Win32Api.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != 0)
        {
            Win32Api.PostMessageW(_hwnd, Win32Api.WM_CLOSE, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(2));
            _hwnd = 0;
        }

        _ready.Dispose();
    }
}
