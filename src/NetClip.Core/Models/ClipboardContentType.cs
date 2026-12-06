namespace NetClip.Core.Models;

public enum ClipboardContentType
{
    Text = 0,
    Image = 1,
    Files = 2
}

public enum SemanticClipKind
{
    Text = 0,
    Code = 1,
    Json = 2,
    Cli = 3,
    Link = 4,
    Image = 5,
    Files = 6,
    Latex = 7
}

public enum AppThemeMode
{
    Light = 0,
    Dark = 1,
    System = 2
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
