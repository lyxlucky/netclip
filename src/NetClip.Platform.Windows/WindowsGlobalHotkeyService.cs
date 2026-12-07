using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Multi-hotkey Win32 global hotkey manager supporting primary QuickPaste, Workbench,
/// Plain-Text Paste, Pause/Resume, and per-clip dedicated hotkeys concurrently.
/// Recycles Win32 hotkey IDs strictly within 0x0001..0xBFFF and rolls back failed re-registrations.
/// </summary>
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const int PrimaryHotkeyId = 0x4E43; // "NC"
    private const int MinDynamicHotkeyId = 0x4E44;
    private const int MaxWin32HotkeyId = 0xBFFF;

    private readonly IWindowsHotkeyWindow _messageWindow;
    private readonly IWindowsHotkeyNative _native;
    private readonly ILogger<WindowsGlobalHotkeyService> _logger;
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _actionToId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _idToAction = new();
    private readonly Dictionary<string, (uint NativeModifiers, uint VirtualKey)> _actionToBinding = new(StringComparer.Ordinal);
    private readonly Queue<int> _recycledIds = new();
    private int _nextHotkeyId = MinDynamicHotkeyId;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;
    public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed;

    public WindowsGlobalHotkeyService(
        WindowsMessageWindow messageWindow,
        ILogger<WindowsGlobalHotkeyService>? logger = null)
        : this(messageWindow, Win32HotkeyNative.Instance, logger)
    {
    }

    internal WindowsGlobalHotkeyService(
        IWindowsHotkeyWindow messageWindow,
        IWindowsHotkeyNative native,
        ILogger<WindowsGlobalHotkeyService>? logger = null)
    {
        _messageWindow = messageWindow ?? throw new ArgumentNullException(nameof(messageWindow));
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _logger = logger ?? NullLogger<WindowsGlobalHotkeyService>.Instance;
        _messageWindow.HotkeyTriggered += OnHotkeyTriggered;
    }

    public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key)
        => RegisterNamed(HotkeyActionIds.QuickPaste, modifiers, key);

    public HotkeyRegistrationResult RegisterNamed(string actionId, HotkeyModifiers modifiers, string key)
    {
        if (_disposed)
        {
            return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_Disposed));
        }

        if (string.IsNullOrWhiteSpace(actionId))
        {
            return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_EmptyActionId));
        }

        if (modifiers == HotkeyModifiers.None)
        {
            return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_ModifierRequired));
        }

        if (!TryMapVirtualKey(key, out var vk))
        {
            return new HotkeyRegistrationResult(false, Loc.F(LKeys.Windows_Hotkey_UnsupportedKey, key));
        }

        uint nativeModifiers = Win32Api.MOD_NOREPEAT;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) nativeModifiers |= Win32Api.MOD_ALT;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) nativeModifiers |= Win32Api.MOD_CONTROL;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) nativeModifiers |= Win32Api.MOD_SHIFT;
        if (modifiers.HasFlag(HotkeyModifiers.Win)) nativeModifiers |= Win32Api.MOD_WIN;

        try
        {
            return _messageWindow.Invoke(hwnd =>
            {
                int targetId;
                (uint NativeModifiers, uint VirtualKey)? previousBinding = null;
                var hadPrevious = false;

                lock (_lock)
                {
                    if (_disposed)
                    {
                        return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_Disposed));
                    }

                    if (_actionToId.TryGetValue(actionId, out var existingId))
                    {
                        if (_actionToBinding.TryGetValue(actionId, out var prev))
                        {
                            // Exact same binding already active -> no-op success
                            if (prev.NativeModifiers == nativeModifiers && prev.VirtualKey == vk)
                            {
                                return new HotkeyRegistrationResult(true);
                            }

                            previousBinding = prev;
                            hadPrevious = true;
                        }

                        _native.UnregisterHotKey(hwnd, existingId);
                        _logger.HotkeyUnregistered(actionId, existingId);
                        _actionToId.Remove(actionId);
                        _idToAction.Remove(existingId);
                        _actionToBinding.Remove(actionId);
                        targetId = existingId;
                    }
                    else
                    {
                        targetId = AllocateHotkeyIdLocked(actionId);
                    }
                }

                var gestureLabel = AppSettings.FormatHotkey(modifiers, key);
                if (_native.RegisterHotKey(hwnd, targetId, nativeModifiers, vk, out var err))
                {
                    var disposedDuringRegister = false;
                    lock (_lock)
                    {
                        if (_disposed)
                        {
                            disposedDuringRegister = true;
                        }
                        else
                        {
                            _actionToId[actionId] = targetId;
                            _idToAction[targetId] = actionId;
                            _actionToBinding[actionId] = (nativeModifiers, vk);
                        }
                    }

                    if (disposedDuringRegister)
                    {
                        _native.UnregisterHotKey(hwnd, targetId);
                        return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_Disposed));
                    }

                    _logger.HotkeyRegistered(actionId, gestureLabel, targetId);
                    return new HotkeyRegistrationResult(true);
                }

                // Roll back to previous working hotkey so failed rebind never leaves user without a hotkey
                var rolledBack = false;
                if (hadPrevious && previousBinding.HasValue &&
                    _native.RegisterHotKey(hwnd, targetId, previousBinding.Value.NativeModifiers, previousBinding.Value.VirtualKey, out _))
                {
                    rolledBack = true;
                    lock (_lock)
                    {
                        _actionToId[actionId] = targetId;
                        _idToAction[targetId] = actionId;
                        _actionToBinding[actionId] = previousBinding.Value;
                    }
                }
                else
                {
                    lock (_lock)
                    {
                        RecycleIdLocked(targetId);
                    }
                }

                _logger.HotkeyRegistrationFailed(actionId, gestureLabel, err, rolledBack);
                var reason = err == 1409
                    ? Loc.T(LKeys.Windows_Hotkey_AlreadyInUse)
                    : Loc.F(LKeys.Windows_Hotkey_Win32RegisterFailed, err);
                return new HotkeyRegistrationResult(false, reason);
            });
        }
        catch (ObjectDisposedException)
        {
            return new HotkeyRegistrationResult(false, Loc.T(LKeys.Windows_Hotkey_Disposed));
        }
    }

    public void Unregister() => UnregisterNamed(HotkeyActionIds.QuickPaste);

    public void UnregisterNamed(string actionId)
    {
        try
        {
            _messageWindow.Invoke(hwnd =>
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
                    _actionToBinding.Remove(actionId);
                    RecycleIdLocked(existingId);
                }

                _native.UnregisterHotKey(hwnd, existingId);
                _logger.HotkeyUnregistered(actionId, existingId);
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void UnregisterByPrefix(string prefix)
    {
        try
        {
            _messageWindow.Invoke(hwnd =>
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
                        _actionToBinding.Remove(key);
                        RecycleIdLocked(id);
                    }
                }

                foreach (var id in idsToUnregister)
                {
                    _native.UnregisterHotKey(hwnd, id);
                }

                _logger.HotkeysBulkUnregistered(idsToUnregister.Count, $"prefix:{prefix}");
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void UnregisterAll()
    {
        try
        {
            _messageWindow.Invoke(hwnd =>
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
                    _actionToBinding.Clear();
                    _recycledIds.Clear();
                    _nextHotkeyId = MinDynamicHotkeyId;
                }

                foreach (var id in ids)
                {
                    _native.UnregisterHotKey(hwnd, id);
                }

                _logger.HotkeysBulkUnregistered(ids.Count, "all");
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private int AllocateHotkeyIdLocked(string actionId)
    {
        if (string.Equals(actionId, HotkeyActionIds.QuickPaste, StringComparison.Ordinal) &&
            !_idToAction.ContainsKey(PrimaryHotkeyId))
        {
            return PrimaryHotkeyId;
        }

        while (_recycledIds.Count > 0)
        {
            var recycled = _recycledIds.Dequeue();
            if (recycled >= MinDynamicHotkeyId && recycled <= MaxWin32HotkeyId && !_idToAction.ContainsKey(recycled))
            {
                return recycled;
            }
        }

        // Scan within valid Win32 user hotkey ID range (0x0001..0xBFFF)
        var start = _nextHotkeyId;
        while (true)
        {
            if (_nextHotkeyId > MaxWin32HotkeyId)
            {
                _nextHotkeyId = MinDynamicHotkeyId;
            }

            var candidate = _nextHotkeyId++;
            if (!_idToAction.ContainsKey(candidate))
            {
                return candidate;
            }

            if (_nextHotkeyId == start)
            {
                throw new InvalidOperationException("No available Win32 hotkey IDs remain.");
            }
        }
    }

    private void RecycleIdLocked(int id)
    {
        if (id >= MinDynamicHotkeyId && id <= MaxWin32HotkeyId)
        {
            _recycledIds.Enqueue(id);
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

        _logger.HotkeyTriggered(actionId, id);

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

        if (k.StartsWith('F') && int.TryParse(k[1..], out var fn) && fn is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + (fn - 1));
            return true;
        }

        virtualKey = k switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "BACKSPACE" or "BACK" => 0x08,
            "DELETE" or "DEL" => 0x2E,
            "INSERT" or "INS" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PRIOR" => 0x21,
            "PAGEDOWN" or "NEXT" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "OEM3" or "OEMTILDE" or "TILDE" or "`" or "~" => 0xC0,
            "OEMMINUS" or "-" => 0xBD,
            "OEMPLUS" or "=" => 0xBB,
            "OEMOPENBRACKETS" or "[" => 0xDB,
            "OEMCLOSEBRACKETS" or "]" => 0xDD,
            "OEMPIPE" or "\\" => 0xDC,
            "OEMSEMICOLON" or ";" => 0xBA,
            "OEMQUOTES" or "'" => 0xDE,
            "OEMCOMMA" or "," => 0xBC,
            "OEMPERIOD" or "." => 0xBE,
            "OEMQUESTION" or "/" => 0xBF,
            _ => 0
        };

        return virtualKey != 0;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _messageWindow.HotkeyTriggered -= OnHotkeyTriggered;
        UnregisterAll();
    }
}
