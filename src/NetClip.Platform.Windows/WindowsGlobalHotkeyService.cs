using System.Runtime.InteropServices;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const int HotkeyId = 0x4E43; // "NC"

    private readonly WindowsMessageWindow _messageWindow;
    private bool _registered;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;

    public WindowsGlobalHotkeyService(WindowsMessageWindow messageWindow)
    {
        _messageWindow = messageWindow;
        _messageWindow.HotkeyTriggered += OnHotkeyTriggered;
    }

    public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key)
    {
        if (_disposed)
        {
            return new HotkeyRegistrationResult(false, "热键服务已释放。");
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
            if (_registered)
            {
                Win32Api.UnregisterHotKey(hwnd, HotkeyId);
                _registered = false;
            }

            if (Win32Api.RegisterHotKey(hwnd, HotkeyId, nativeModifiers, vk))
            {
                _registered = true;
                return new HotkeyRegistrationResult(true);
            }

            var err = Marshal.GetLastWin32Error();
            var reason = err == 1409
                ? "该快捷键已被其他程序占用，请更换组合键。"
                : $"注册全局热键失败 (Win32 错误码: {err})。";
            return new HotkeyRegistrationResult(false, reason);
        });
    }

    public void Unregister()
    {
        if (!_registered)
        {
            return;
        }

        _registered = false;
        try
        {
            _messageWindow.Invoke(hwnd => Win32Api.UnregisterHotKey(hwnd, HotkeyId));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnHotkeyTriggered(object? sender, int id)
    {
        if (id == HotkeyId)
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }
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
            "OEM3" or "`" => 0xC0,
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
        Unregister();
    }
}
