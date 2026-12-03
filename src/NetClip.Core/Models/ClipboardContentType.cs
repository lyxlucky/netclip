namespace NetClip.Core.Models;

public enum ClipboardContentType
{
    Text = 0,
    Image = 1,
    Files = 2
}

public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}
