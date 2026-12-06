using NetClip.Core.Models;

namespace NetClip.Core.Services;

public static class HotkeyActionIds
{
    public const string QuickPaste = "quick_paste";
    public const string Workbench = "workbench";
    public const string PlainTextPaste = "plain_text_paste";
    public const string PauseCapture = "pause_capture";
    public const string CopyBufferStorePrefix = "copy_buffer_store_";
    public const string CopyBufferPastePrefix = "copy_buffer_paste_";
    public const string ClipPrefix = "clip:";

    public static string ForCopyBufferStore(int slot) => $"{CopyBufferStorePrefix}{slot}";
    public static string ForCopyBufferPaste(int slot) => $"{CopyBufferPastePrefix}{slot}";
    public static string ForClip(long entryId) => $"{ClipPrefix}{entryId}";

    public static bool TryParseClipId(string actionId, out long entryId)
    {
        entryId = 0;
        return actionId.StartsWith(ClipPrefix, StringComparison.Ordinal) &&
               long.TryParse(actionId[ClipPrefix.Length..], out entryId);
    }

    public static bool TryParseCopyBufferStoreSlot(string actionId, out int slot)
    {
        slot = 0;
        return actionId.StartsWith(CopyBufferStorePrefix, StringComparison.Ordinal) &&
               int.TryParse(actionId[CopyBufferStorePrefix.Length..], out slot) &&
               slot is >= 1 and <= 3;
    }

    public static bool TryParseCopyBufferPasteSlot(string actionId, out int slot)
    {
        slot = 0;
        return actionId.StartsWith(CopyBufferPastePrefix, StringComparison.Ordinal) &&
               int.TryParse(actionId[CopyBufferPastePrefix.Length..], out slot) &&
               slot is >= 1 and <= 3;
    }
}

public static class HotkeyParser
{
    public static bool TryParseGesture(string? gesture, out HotkeyModifiers modifiers, out string key)
    {
        modifiers = HotkeyModifiers.None;
        key = string.Empty;

        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        string? parsedKey = null;
        foreach (var rawPart in parts)
        {
            var token = rawPart.Trim();
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Control;
            }
            else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Alt;
            }
            else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Shift;
            }
            else if (token.Equals("Win", StringComparison.OrdinalIgnoreCase) ||
                     token.Equals("Meta", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Win;
            }
            else if (parsedKey is null)
            {
                parsedKey = NormalizeKeyName(token);
            }
            else
            {
                return false;
            }
        }

        if (modifiers == HotkeyModifiers.None || string.IsNullOrWhiteSpace(parsedKey))
        {
            return false;
        }

        key = parsedKey;
        return true;
    }

    public static string FormatGesture(HotkeyModifiers modifiers, string? key)
    {
        if (modifiers == HotkeyModifiers.None || string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        var normalizedKey = NormalizeKeyName(key);
        if (string.IsNullOrEmpty(normalizedKey))
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(normalizedKey);
        return string.Join("+", parts);
    }

    public static string NormalizeKeyName(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return string.Empty;
        }

        var upper = token.Trim().ToUpperInvariant();
        if (upper.Length == 1 && ((upper[0] >= 'A' && upper[0] <= 'Z') || (upper[0] >= '0' && upper[0] <= '9')))
        {
            return upper;
        }

        if (upper.StartsWith('F') && int.TryParse(upper[1..], out var fn) && fn is >= 1 and <= 24)
        {
            return upper;
        }

        return upper switch
        {
            "SPACE" => "Space",
            "ENTER" or "RETURN" => "Enter",
            "TAB" => "Tab",
            "INSERT" or "INS" => "Insert",
            "DELETE" or "DEL" => "Delete",
            "HOME" => "Home",
            "END" => "End",
            "PAGEUP" or "PRIOR" or "PGUP" => "PageUp",
            "PAGEDOWN" or "NEXT" or "PGDN" => "PageDown",
            "LEFT" => "Left",
            "UP" => "Up",
            "RIGHT" => "Right",
            "DOWN" => "Down",
            "`" or "~" or "OEM3" or "OEMTILDE" or "TILDE" => "~",
            "-" or "OEMMINUS" or "MINUS" => "-",
            "=" or "OEMPLUS" or "EQUALS" => "=",
            "[" or "OEMOPENBRACKETS" or "OEM4" => "[",
            "]" or "OEMCLOSEBRACKETS" or "OEM6" => "]",
            "\\" or "OEMPIPE" or "OEM5" or "BACKSLASH" => "\\",
            ";" or "OEMSEMICOLON" or "OEM1" or "SEMICOLON" => ";",
            "'" or "OEMQUOTES" or "OEM7" or "QUOTE" => "'",
            "," or "OEMCOMMA" or "COMMA" => ",",
            "." or "OEMPERIOD" or "PERIOD" => ".",
            "/" or "OEMQUESTION" or "OEM2" or "SLASH" => "/",
            _ => string.Empty
        };
    }

    public const string QuickPasteRangeCtrl = "Ctrl + 1 .. 9";
    public const string QuickPasteRangeAlt = "Alt + 1 .. 9";
    public const string QuickPasteRangeCtrlAlt = "Ctrl + Alt + 1 .. 9";
    public const string QuickPasteRangeDisabled = "Disabled";

    public static string NormalizeQuickPasteRange(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return QuickPasteRangeCtrl;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals(QuickPasteRangeDisabled, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Off", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("禁用", StringComparison.Ordinal))
        {
            return QuickPasteRangeDisabled;
        }

        var hasCtrl = trimmed.Contains("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                      trimmed.Contains("Control", StringComparison.OrdinalIgnoreCase);
        var hasAlt = trimmed.Contains("Alt", StringComparison.OrdinalIgnoreCase);

        if (hasCtrl && hasAlt)
        {
            return QuickPasteRangeCtrlAlt;
        }

        if (hasAlt)
        {
            return QuickPasteRangeAlt;
        }

        return QuickPasteRangeCtrl;
    }

    public static bool TryGetQuickPasteRangeModifiers(string? raw, out HotkeyModifiers modifiers)
    {
        var normalized = NormalizeQuickPasteRange(raw);
        switch (normalized)
        {
            case QuickPasteRangeCtrl:
                modifiers = HotkeyModifiers.Control;
                return true;
            case QuickPasteRangeAlt:
                modifiers = HotkeyModifiers.Alt;
                return true;
            case QuickPasteRangeCtrlAlt:
                modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt;
                return true;
            default:
                modifiers = HotkeyModifiers.None;
                return false;
        }
    }

    public static string FormatQuickIndexLabel(string? range, int quickIndex, bool singleDigitEnabled)
    {
        if (quickIndex is < 1 or > 9)
        {
            return string.Empty;
        }

        return NormalizeQuickPasteRange(range) switch
        {
            QuickPasteRangeCtrl => $"Ctrl+{quickIndex}",
            QuickPasteRangeAlt => $"Alt+{quickIndex}",
            QuickPasteRangeCtrlAlt => $"Ctrl+Alt+{quickIndex}",
            QuickPasteRangeDisabled => singleDigitEnabled ? $"{quickIndex}" : string.Empty,
            _ => $"Ctrl+{quickIndex}"
        };
    }

    public static string FormatCompactQuickIndexLabel(string? range, int quickIndex, bool singleDigitEnabled)
    {
        if (quickIndex is < 1 or > 9)
        {
            return string.Empty;
        }

        return NormalizeQuickPasteRange(range) switch
        {
            QuickPasteRangeCtrl => $"^{quickIndex}",
            QuickPasteRangeAlt => $"Alt+{quickIndex}",
            QuickPasteRangeCtrlAlt => $"^!{quickIndex}",
            QuickPasteRangeDisabled => singleDigitEnabled ? $"#{quickIndex}" : string.Empty,
            _ => $"^{quickIndex}"
        };
    }
}
