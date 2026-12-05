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

        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(NormalizeKeyName(key));
        return string.Join("+", parts);
    }

    private static string NormalizeKeyName(string token)
    {
        var upper = token.Trim().ToUpperInvariant();
        if (upper.Length == 1 && ((upper[0] >= 'A' && upper[0] <= 'Z') || (upper[0] >= '0' && upper[0] <= '9')))
        {
            return upper;
        }

        if (upper.StartsWith('F') && int.TryParse(upper[1..], out var fn) && fn is >= 1 and <= 12)
        {
            return upper;
        }

        return upper switch
        {
            "SPACE" => "Space",
            "ENTER" or "RETURN" => "Enter",
            "INSERT" or "INS" => "Insert",
            "HOME" => "Home",
            "END" => "End",
            "`" or "~" or "OEM3" or "OEMTILDE" or "TILDE" => "~",
            _ => string.Empty
        };
    }
}
