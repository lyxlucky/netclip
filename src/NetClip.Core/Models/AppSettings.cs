namespace NetClip.Core.Models;

public enum WindowPositionMode
{
    CenterScreen = 0,
    AtCaret = 1,
    AtCursor = 2,
    RememberLast = 3
}

public enum PasteShortcutStyle
{
    CtrlV = 0,
    ShiftInsert = 1,
    CtrlShiftV = 2
}

public sealed record AppPasteRule(string ProcessName, PasteShortcutStyle Shortcut);

public sealed record AppSettings
{
    public const int DefaultMaxClipSizeMB = 25;
    public const int MinMaxClipSizeMB = 1;
    public const int MaxAllowedClipSizeMB = 500;
    public const int DefaultPasteDelayMs = 70;

    public int MaxHistoryItems { get; init; } = 2000;
    public int MaxClipSizeMB { get; init; } = DefaultMaxClipSizeMB;
    public HotkeyModifiers HotkeyModifiers { get; init; } = HotkeyModifiers.Alt;
    public string HotkeyKey { get; init; } = "V";
    public bool AutoPasteOnSelect { get; init; } = true;
    public bool PasteAsPlainTextByDefault { get; init; } = false;
    public int PasteDelayMs { get; init; } = DefaultPasteDelayMs;
    public bool LaunchAtStartup { get; init; } = false;
    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.Light;
    public string BlurIntensity { get; init; } = "高 (24px)";
    public int WindowOpacityPercent { get; init; } = 82;
    public WindowPositionMode WindowPositionMode { get; init; } = WindowPositionMode.CenterScreen;
    public int? SavedQuickPasteX { get; init; }
    public int? SavedQuickPasteY { get; init; }
    public double? SavedQuickPasteWidth { get; init; }
    public double? SavedQuickPasteHeight { get; init; }
    public int? SavedWorkbenchX { get; init; }
    public int? SavedWorkbenchY { get; init; }
    public double? SavedWorkbenchWidth { get; init; }
    public double? SavedWorkbenchHeight { get; init; }
    public bool CaptureEnabled { get; init; } = true;
    public IReadOnlyList<string> IgnoredApps { get; init; } = DefaultIgnoredApps;
    public IReadOnlyList<AppPasteRule> CustomPasteRules { get; init; } = DefaultCustomPasteRules;

    public long MaxClipSizeBytes => (long)Math.Clamp(MaxClipSizeMB, MinMaxClipSizeMB, MaxAllowedClipSizeMB) * 1024L * 1024L;

    public static IReadOnlyList<string> DefaultIgnoredApps { get; } = new[]
    {
        "1Password",
        "KeePassXC",
        "Bitwarden"
    };

    public static IReadOnlyList<AppPasteRule> DefaultCustomPasteRules { get; } = new[]
    {
        new AppPasteRule("WindowsTerminal", PasteShortcutStyle.CtrlShiftV),
        new AppPasteRule("putty", PasteShortcutStyle.ShiftInsert),
        new AppPasteRule("mintty", PasteShortcutStyle.ShiftInsert),
        new AppPasteRule("xshell", PasteShortcutStyle.ShiftInsert)
    };

    public PasteShortcutStyle ResolvePasteShortcut(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return PasteShortcutStyle.CtrlV;
        }

        var clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        foreach (var rule in CustomPasteRules)
        {
            var ruleClean = rule.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? rule.ProcessName[..^4]
                : rule.ProcessName;

            if (string.Equals(ruleClean, clean, StringComparison.OrdinalIgnoreCase))
            {
                return rule.Shortcut;
            }
        }

        return PasteShortcutStyle.CtrlV;
    }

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
