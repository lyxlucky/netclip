using NetClip.Core.Localization;

namespace NetClip.Core.Models;

public static class ClipboardFormatNames
{
    public const string Html = "HTML Format";
    public const string Rtf = "Rich Text Format";
    public const string UnicodeText = "CF_UNICODETEXT";
}

public sealed record ClipboardFormatData(string FormatName, byte[] Data);

public sealed record ClipboardEntry
{
    public long Id { get; init; }
    public ClipboardContentType ContentType { get; init; }
    public SemanticClipKind SemanticKind { get; init; } = SemanticClipKind.Text;
    public string ContentHash { get; init; } = string.Empty;
    public string? TextContent { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public string? Alias { get; init; }
    public string? ImagePath { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableFormats { get; init; } = Array.Empty<string>();
    public long ByteSize { get; init; }
    public string? SourceApp { get; init; }
    public bool IsFromLan { get; init; }
    public bool AllowLanBroadcast { get; init; } = true;
    public bool IsSensitive { get; init; }
    public string? OriginDeviceName { get; init; }
    public string? OriginDeviceIp { get; init; }
    public bool IsPinned { get; init; }
    public bool NeverAutoDelete { get; init; }
    public string? HotkeyGesture { get; init; }
    public int PasteCount { get; init; }
    public long? GroupId { get; init; }
    public string? GroupName { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset LastUsedAtUtc { get; init; }

    public bool HasHotkey => !string.IsNullOrWhiteSpace(HotkeyGesture);
    public bool IsCleanupProtected => IsPinned || GroupId.HasValue || NeverAutoDelete || HasHotkey;
    public bool HasRichFormats => AvailableFormats.Any(f =>
        string.Equals(f, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(f, ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase));
}

public sealed record ClipGroup
{
    public long Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string IconKey { get; init; } = "folder";
    public string AccentKind { get; init; } = "secondary";
    public int EntryCount { get; init; }
    public bool HasEnabledAutoRule { get; init; }
    public string RuleSummaryLabel { get; init; } = Loc.T(LKeys.Core_Group_ManualRuleLabel);
    public DateTimeOffset CreatedAtUtc { get; init; }
}

public enum AutoRuleConditionType
{
    Json = 0,
    Regex = 1,
    UrlContains = 2,
    SourceApp = 3
}

public sealed record AutoRule
{
    public long Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public AutoRuleConditionType ConditionType { get; init; }
    public string Pattern { get; init; } = string.Empty;
    public string? SourceAppFilter { get; init; }
    public long TargetGroupId { get; init; }
    public string TargetGroupName { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public int Priority { get; init; } = 100;
}
