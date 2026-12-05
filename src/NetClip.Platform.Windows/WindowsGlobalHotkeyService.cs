using System.Runtime.InteropServices;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Multi-hotkey Win32 global hotkey manager supporting primary QuickPaste, Workbench,
/// Plain-Text Paste, Copy Buffers (1-3), and per-clip dedicated hotkeys concurrently.
/// </summary>
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const int PrimaryHotkeyId = 0x4E43; // "NC"

    private readonly WindowsMessageWindow _messageWindow;
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _actionToId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _idToAction = new();
    private int _nextHotkeyId = PrimaryHotkeyId + 1;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;
    public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed;

    public WindowsGlobalHotkeyService(WindowsMessageWindow messageWindow)
    {
        _messageWindow = messageWindow;
        _messageWindow.HotkeyTriggered += OnHotkeyTriggered;
    }

    public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key)
        => RegisterNamed(HotkeyActionIds.QuickPaste, modifiers, key);

    public HotkeyRegistrationResult RegisterNamed(string actionId, HotkeyModifiers modifiers, string key)
    {
        if (_disposed)
        {
            return new HotkeyRegistrationResult(false, "热键服务已释放。");
        }

        if (string.IsNullOrWhiteSpace(actionId))
        {
            return new HotkeyRegistrationResult(false, "热键标识不能为空。");
        }

        if (modifiers == HotkeyModifiers.None)
        {
            return new HotkeyRegistrationResult(false, "全局热键必须至少包含一个修饰键（Alt / Ctrl / Shift / Win）。");
        }

        if (!TryMapVirtualKey(key, out var vk))
        {
            return new HotkeyRegistrationResult(false, $"不支持的按键名称：{key}");
        }

        uint nativeModifiers = Win32Api.MOD_NOREPEAT;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) nativeModifiers |= Win32Api.MOD_ALT;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) nativeModifiers |= Win32Api.MOD_CONTROL;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) nativeModifiers |= Win32Api.MOD_SHIFT;
        if (modifiers.HasFlag(HotkeyModifiers.Win)) nativeModifiers |= Win32Api.MOD_WIN;

        return _messageWindow.Invoke(hwnd =>
        {
            int targetId;
            lock (_lock)
            {
                if (_actionToId.TryGetValue(actionId, out var existingId))
                {
                    Win32Api.UnregisterHotKey(hwnd, existingId);
                    _actionToId.Remove(actionId);
                    _idToAction.Remove(existingId);
                    targetId = existingId;
                }
                else
                {
                    targetId = string.Equals(actionId, HotkeyActionIds.QuickPaste, StringComparison.Ordinal)
                        ? PrimaryHotkeyId
                        : _nextHotkeyId++;
                }
            }

            if (Win32Api.RegisterHotKey(hwnd, targetId, nativeModifiers, vk))
            {
                lock (_lock)
                {
                    _actionToId[actionId] = targetId;
                    _idToAction[targetId] = actionId;
                }

                return new HotkeyRegistrationResult(true);
            }

            var err = Marshal.GetLastWin32Error();
            var reason = err == 1409
                ? "该快捷键已被其他程序占用，请更换组合键。"
                : $"注册全局热键失败 (Win32 错误码: {err})。";
            return new HotkeyRegistrationResult(false, reason);
        });
    }

    public void Unregister() => UnregisterNamed(HotkeyActionIds.QuickPaste);

    public void UnregisterNamed(string actionId)
    {
        int existingId;
        lock (_lock)
        {
            if (!_actionToId.TryGetValue(actionId, out existingId))
            {
                return;
            }

            _actionToId.Remove(actionId);
            _idToAction.Remove(existingId);
        }

        try
        {
            _messageWindow.Invoke(hwnd => Win32Api.UnregisterHotKey(hwnd, existingId));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void UnregisterByPrefix(string prefix)
    {
        List<int> idsToUnregister;
        lock (_lock)
        {
            var keys = _actionToId.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (keys.Count == 0)
            {
                return;
            }

            idsToUnregister = new List<int>(keys.Count);
            foreach (var key in keys)
            {
                var id = _actionToId[key];
                idsToUnregister.Add(id);
                _actionToId.Remove(key);
                _idToAction.Remove(id);
            }
        }

        try
        {
            _messageWindow.Invoke(hwnd =>
            {
                foreach (var id in idsToUnregister)
                {
                    Win32Api.UnregisterHotKey(hwnd, id);
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void UnregisterAll()
    {
        List<int> ids;
        lock (_lock)
        {
            if (_actionToId.Count == 0)
            {
                return;
            }

            ids = _actionToId.Values.ToList();
            _actionToId.Clear();
            _idToAction.Clear();
        }

        try
        {
            _messageWindow.Invoke(hwnd =>
            {
                foreach (var id in ids)
                {
                    Win32Api.UnregisterHotKey(hwnd, id);
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnHotkeyTriggered(object? sender, int id)
    {
        string? actionId;
        lock (_lock)
        {
            _idToAction.TryGetValue(id, out actionId);
        }

        if (string.IsNullOrEmpty(actionId))
        {
            return;
        }

        if (string.Equals(actionId, HotkeyActionIds.QuickPaste, StringComparison.Ordinal))
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }

        NamedHotkeyPressed?.Invoke(this, new HotkeyPressedEventArgs(actionId));
    }

    public static bool TryMapVirtualKey(string key, out uint virtualKey)
    {
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var k = key.Trim().ToUpperInvariant();
        if (k.Length == 1)
        {
            var ch = k[0];
            if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                virtualKey = ch;
                return true;
            }
        }

        if (k.StartsWith('F') && int.TryParse(k[1..], out var fn) && fn is >= 1 and <= 12)
        {
            virtualKey = (uint)(0x70 + (fn - 1));
            return true;
        }

        virtualKey = k switch
        {
            "SPACE" => 0x20,
            "INSERT" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "OEM3" or "OEMTILDE" or "TILDE" or "`" or "~" => 0xC0,
            _ => 0
        };

        return virtualKey != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _messageWindow.HotkeyTriggered -= OnHotkeyTriggered;
        UnregisterAll();
    }
}
