using Avalonia.Input;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Services;

/// <summary>
/// Matches Avalonia KeyEventArgs against user-configured in-window shortcut strings
/// (e.g. "Shift + Enter", "Space", "Ctrl + M", "Ctrl + P") persisted in AppSettings.
/// </summary>
public static class InWindowShortcutMatcher
{
    private static readonly (Key Key, KeyModifiers Modifiers, string ActionKey)[] ReservedShortcuts =
    [
        (Key.F, KeyModifiers.Control, LKeys.Shortcuts_Reserved_FocusSearch),
        (Key.OemComma, KeyModifiers.Control, LKeys.Shortcuts_Reserved_OpenSettings),
        (Key.E, KeyModifiers.Control, LKeys.Shortcuts_Reserved_EditClip),
        (Key.Z, KeyModifiers.Control, LKeys.Shortcuts_Reserved_UndoDelete),
        (Key.R, KeyModifiers.Alt, LKeys.Shortcuts_Reserved_ToggleRegex),
        (Key.C, KeyModifiers.Alt, LKeys.Shortcuts_Reserved_ToggleCase),
        (Key.T, KeyModifiers.Alt, LKeys.Shortcuts_Reserved_LockQuickPaste),
        (Key.Space, KeyModifiers.Control, LKeys.Shortcuts_Reserved_LockQuickPaste),
        (Key.F3, KeyModifiers.None, LKeys.Shortcuts_Reserved_QuickPreview),
        (Key.OemPlus, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomIn),
        (Key.Add, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomIn),
        (Key.OemMinus, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomOut),
        (Key.Subtract, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomOut),
        (Key.D0, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomReset),
        (Key.NumPad0, KeyModifiers.Control, LKeys.Shortcuts_Reserved_ZoomReset),
        (Key.Enter, KeyModifiers.None, LKeys.Shortcuts_Reserved_PasteSelected),
        (Key.Escape, KeyModifiers.None, LKeys.Shortcuts_Reserved_CloseOrDismiss),
        (Key.Delete, KeyModifiers.None, LKeys.Shortcuts_Reserved_DeleteSelected)
    ];

    public static bool Matches(KeyEventArgs e, string? configuredGesture, Key defaultKey, KeyModifiers defaultModifiers)
    {
        if (TryParse(configuredGesture, out var key, out var modifiers))
        {
            return e.Key == key && NormalizeModifiers(e.KeyModifiers) == modifiers;
        }

        return e.Key == defaultKey && NormalizeModifiers(e.KeyModifiers) == defaultModifiers;
    }

    public static bool MatchesQuickPasteDigit(
        Key key,
        KeyModifiers modifiers,
        string? configuredRange,
        bool singleDigitEnabled,
        bool isSearchFocused,
        out int digit)
    {
        digit = MapDigitKey(key);
        if (digit is < 1 or > 9)
        {
            return false;
        }

        var normalizedMods = NormalizeModifiers(modifiers);
        if (HotkeyParser.TryGetQuickPasteRangeModifiers(configuredRange, out var rangeMods))
        {
            var requiredKeyMods = ToAvaloniaModifiers(rangeMods);
            if (normalizedMods == requiredKeyMods)
            {
                return true;
            }
        }

        return !isSearchFocused &&
               normalizedMods == KeyModifiers.None &&
               singleDigitEnabled;
    }

    public static bool TryGetReservedShortcutConflict(
        string? gesture,
        string? quickPasteRange,
        out string reservedActionName)
    {
        reservedActionName = string.Empty;
        if (!TryParse(gesture, out var key, out var mods))
        {
            return false;
        }

        var normalizedMods = NormalizeModifiers(mods);
        foreach (var (reservedKey, reservedMods, actionKey) in ReservedShortcuts)
        {
            if (key == reservedKey && normalizedMods == reservedMods)
            {
                reservedActionName = Loc.T(actionKey);
                return true;
            }
        }

        var digit = MapDigitKey(key);
        if (digit is >= 1 and <= 9 &&
            HotkeyParser.TryGetQuickPasteRangeModifiers(quickPasteRange, out var rangeMods) &&
            normalizedMods == ToAvaloniaModifiers(rangeMods))
        {
            reservedActionName = Loc.F(LKeys.Shortcuts_Reserved_QuickPasteDigits, HotkeyParser.NormalizeQuickPasteRange(quickPasteRange));
            return true;
        }

        return false;
    }

    public static bool AreSameGesture(string? gestureA, string? gestureB)
    {
        if (!TryParse(gestureA, out var keyA, out var modsA) ||
            !TryParse(gestureB, out var keyB, out var modsB))
        {
            return false;
        }

        return keyA == keyB && NormalizeModifiers(modsA) == NormalizeModifiers(modsB);
    }

    public static bool TryParse(string? gesture, out Key key, out KeyModifiers modifiers)
    {
        key = Key.None;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        var trimmedGesture = gesture.Trim();
        var trailingPlusKey = false;
        if (trimmedGesture.Equals("+", StringComparison.Ordinal))
        {
            key = Key.OemPlus;
            return true;
        }

        if (trimmedGesture.EndsWith("++", StringComparison.Ordinal) ||
            trimmedGesture.EndsWith("+ +", StringComparison.Ordinal))
        {
            trailingPlusKey = true;
            trimmedGesture = trimmedGesture[..^1].TrimEnd();
            if (trimmedGesture.EndsWith('+'))
            {
                trimmedGesture = trimmedGesture[..^1].TrimEnd();
            }
        }

        var parts = trimmedGesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var modifierEndIndex = trailingPlusKey ? parts.Length : parts.Length - 1;
        for (var i = 0; i < modifierEndIndex; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": modifiers |= KeyModifiers.Control; break;
                case "ALT": modifiers |= KeyModifiers.Alt; break;
                case "SHIFT": modifiers |= KeyModifiers.Shift; break;
                case "WIN" or "META": modifiers |= KeyModifiers.Meta; break;
                default: return false;
            }
        }

        if (trailingPlusKey)
        {
            key = Key.OemPlus;
            return true;
        }

        var rawKeyToken = parts[^1].Trim();
        if (rawKeyToken.Equals("ESC", StringComparison.OrdinalIgnoreCase) ||
            rawKeyToken.Equals("ESCAPE", StringComparison.OrdinalIgnoreCase))
        {
            key = Key.Escape;
            return true;
        }

        if (rawKeyToken.Equals("ADD", StringComparison.OrdinalIgnoreCase) ||
            rawKeyToken.Equals("NUMPADADD", StringComparison.OrdinalIgnoreCase))
        {
            key = Key.Add;
            return true;
        }

        if (rawKeyToken.Equals("SUBTRACT", StringComparison.OrdinalIgnoreCase) ||
            rawKeyToken.Equals("NUMPADSUBTRACT", StringComparison.OrdinalIgnoreCase))
        {
            key = Key.Subtract;
            return true;
        }

        if (rawKeyToken.Equals("NUMPAD0", StringComparison.OrdinalIgnoreCase))
        {
            key = Key.NumPad0;
            return true;
        }

        var canonical = HotkeyParser.NormalizeKeyName(rawKeyToken);
        if (string.IsNullOrEmpty(canonical))
        {
            return false;
        }

        key = MapCanonicalKeyToAvaloniaKey(canonical);
        return key != Key.None;
    }

    private static Key MapCanonicalKeyToAvaloniaKey(string canonical)
    {
        if (canonical.Length == 1)
        {
            var ch = canonical[0];
            if (ch is >= 'A' and <= 'Z') return Key.A + (ch - 'A');
            if (ch is >= '0' and <= '9') return Key.D0 + (ch - '0');
        }

        if (canonical.StartsWith('F') && int.TryParse(canonical[1..], out var fn) && fn is >= 1 and <= 24)
        {
            return Key.F1 + (fn - 1);
        }

        return canonical switch
        {
            "Space" => Key.Space,
            "Enter" => Key.Enter,
            "Tab" => Key.Tab,
            "Insert" => Key.Insert,
            "Delete" => Key.Delete,
            "Home" => Key.Home,
            "End" => Key.End,
            "PageUp" => Key.PageUp,
            "PageDown" => Key.PageDown,
            "Left" => Key.Left,
            "Up" => Key.Up,
            "Right" => Key.Right,
            "Down" => Key.Down,
            "~" => Key.OemTilde,
            "-" => Key.OemMinus,
            "=" => Key.OemPlus,
            "[" => Key.OemOpenBrackets,
            "]" => Key.OemCloseBrackets,
            "\\" => Key.OemPipe,
            ";" => Key.OemSemicolon,
            "'" => Key.OemQuotes,
            "," => Key.OemComma,
            "." => Key.OemPeriod,
            "/" => Key.OemQuestion,
            _ => Key.None
        };
    }

    public static int MapDigitKey(Key key) => key switch
    {
        Key.D1 or Key.NumPad1 => 1,
        Key.D2 or Key.NumPad2 => 2,
        Key.D3 or Key.NumPad3 => 3,
        Key.D4 or Key.NumPad4 => 4,
        Key.D5 or Key.NumPad5 => 5,
        Key.D6 or Key.NumPad6 => 6,
        Key.D7 or Key.NumPad7 => 7,
        Key.D8 or Key.NumPad8 => 8,
        Key.D9 or Key.NumPad9 => 9,
        _ => 0
    };

    private static KeyModifiers ToAvaloniaModifiers(HotkeyModifiers mods)
    {
        var result = KeyModifiers.None;
        if (mods.HasFlag(HotkeyModifiers.Control)) result |= KeyModifiers.Control;
        if (mods.HasFlag(HotkeyModifiers.Alt)) result |= KeyModifiers.Alt;
        if (mods.HasFlag(HotkeyModifiers.Shift)) result |= KeyModifiers.Shift;
        if (mods.HasFlag(HotkeyModifiers.Win)) result |= KeyModifiers.Meta;
        return result;
    }

    private static KeyModifiers NormalizeModifiers(KeyModifiers mods)
        => mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta);
}
