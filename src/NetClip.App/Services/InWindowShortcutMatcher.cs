using Avalonia.Input;

namespace NetClip.App.Services;

/// <summary>
/// Matches Avalonia KeyEventArgs against user-configured in-window shortcut strings
/// (e.g. "Shift + Enter", "Space", "Ctrl + M", "Ctrl + P") persisted in AppSettings.
/// </summary>
public static class InWindowShortcutMatcher
{
    public static bool Matches(KeyEventArgs e, string? configuredGesture, Key defaultKey, KeyModifiers defaultModifiers)
    {
        if (TryParse(configuredGesture, out var key, out var modifiers))
        {
            return e.Key == key && NormalizeModifiers(e.KeyModifiers) == modifiers;
        }

        return e.Key == defaultKey && NormalizeModifiers(e.KeyModifiers) == defaultModifiers;
    }

    public static bool TryParse(string? gesture, out Key key, out KeyModifiers modifiers)
    {
        key = Key.None;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < parts.Length - 1; i++)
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

        var keyToken = parts[^1].Trim().ToUpperInvariant();
        key = keyToken switch
        {
            "SPACE" => Key.Space,
            "ENTER" or "RETURN" => Key.Enter,
            "TAB" => Key.Tab,
            "ESC" or "ESCAPE" => Key.Escape,
            "DELETE" or "DEL" => Key.Delete,
            "INSERT" or "INS" => Key.Insert,
            "HOME" => Key.Home,
            "END" => Key.End,
            "~" or "`" or "OEM3" or "OEMTILDE" => Key.OemTilde,
            _ => TryParseSingleOrNamedKey(keyToken)
        };

        return key != Key.None;
    }

    private static Key TryParseSingleOrNamedKey(string token)
    {
        if (token.Length == 1 && token[0] is >= '0' and <= '9')
        {
            return Key.D0 + (token[0] - '0');
        }

        return Enum.TryParse<Key>(token, ignoreCase: true, out var parsed) ? parsed : Key.None;
    }

    private static KeyModifiers NormalizeModifiers(KeyModifiers mods)
        => mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta);
}
