namespace NetClip.Core.Models;

public sealed record AppSettings
{
    public int MaxHistoryItems { get; init; } = 500;
    public HotkeyModifiers HotkeyModifiers { get; init; } = HotkeyModifiers.Alt;
    public string HotkeyKey { get; init; } = "V";
    public bool AutoPasteOnSelect { get; init; } = true;
    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.System;
    public bool CaptureEnabled { get; init; } = true;
    public IReadOnlyList<string> IgnoredApps { get; init; } = DefaultIgnoredApps;

    public static IReadOnlyList<string> DefaultIgnoredApps { get; } = new[]
    {
        "KeePass",
        "KeePassXC",
        "1Password",
        "Bitwarden",
        "Enpass"
    };

    public string FormatHotkeyDisplay()
    {
        var parts = new List<string>(4);
        if (HotkeyModifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (HotkeyModifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (HotkeyModifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (HotkeyModifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        if (!string.IsNullOrWhiteSpace(HotkeyKey)) parts.Add(HotkeyKey.ToUpperInvariant());
        return string.Join("+", parts);
    }
}
