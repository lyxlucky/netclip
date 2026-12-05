using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.App.Converters;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class ClipboardEntryViewModel : ObservableObject, IDisposable
{
    private readonly string? _fullImagePath;
    private Bitmap? _thumbnail;
    private Bitmap? _fullImage;
    private bool _thumbnailLoaded;
    private bool _fullImageLoaded;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedWithQuickIndex))]
    [NotifyPropertyChangedFor(nameof(IsUnselectedWithQuickIndex))]
    [NotifyPropertyChangedFor(nameof(IsPrimaryFormatBadge))]
    private bool _isSelectedInList;

    public bool IsSelectedWithQuickIndex => IsSelectedInList && HasQuickIndex;
    public bool IsUnselectedWithQuickIndex => !IsSelectedInList && HasQuickIndex;

    public ClipboardEntry Model { get; }

    public long Id => Model.Id;
    public ClipboardContentType ContentType => Model.ContentType;
    public SemanticClipKind SemanticKind => Model.SemanticKind;
    public string SemanticBadgeLabel => ClipboardConverters.FormatSemanticBadgeLabel(Model.SemanticKind);
    public string ShortFormatBadge => NetClip.App.Services.ImageInspectionHelper.DetectShortFormatBadge(Model);
    public string MimeLabel => NetClip.App.Services.ImageInspectionHelper.DetectMimeLabel(Model);
    public string? Alias => Model.Alias;
    public bool HasAlias => !string.IsNullOrWhiteSpace(Model.Alias);
    public bool IsFromLan => Model.IsFromLan;
    public string? OriginDeviceName => Model.OriginDeviceName;
    public string? OriginDeviceIp => Model.OriginDeviceIp;
    public string Sha256Summary => Model.ContentHash;
    public string ExactTimestampDisplay => Model.LastUsedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string TimeOnlyDisplay => Model.LastUsedAtUtc.ToLocalTime().ToString("HH:mm:ss");
    public string WorkbenchDisplayTitle => HasAlias
        ? Model.Alias!
        : (IsImage
            ? $"屏幕截图 {ImageDimensionsLabel ?? "PNG"}"
            : (IsFiles
                ? $"{FileCountLabel} · {(Model.FilePaths.Count > 0 ? Path.GetFileName(Model.FilePaths[0]) : "文件列表")}"
                : TitleLine));
    public string QuickPasteMetaLine
    {
        get
        {
            var parts = new List<string>(5);
            if (IsFromLan && !string.IsNullOrWhiteSpace(OriginDeviceName))
            {
                parts.Add(string.IsNullOrWhiteSpace(OriginDeviceIp)
                    ? $"来自 {OriginDeviceName}"
                    : $"来自 {OriginDeviceName} ({OriginDeviceIp})");
            }
            else
            {
                parts.Add(SourceApp);
            }

            if (HasGroup) parts.Add($"分组: {GroupName}");
            parts.Add(TimeOnlyDisplay);
            parts.Add(SizeLabel);
            if (PasteCount > 0) parts.Add($"已粘贴 {PasteCount} 次");
            return string.Join(" · ", parts);
        }
    }
    public string WorkbenchMetaLeft => HasGroup ? $"{SourceApp} · {GroupName}" : SourceApp;
    public string WorkbenchMetaRight => $"{TimeOnlyDisplay} · {SizeLabel}";
    public string SizeAndPasteCount => $"{SizeLabel} · {PasteCount} 次";
    public int LineCount => string.IsNullOrEmpty(FullText) ? 0 : FullText.Replace("\r\n", "\n").Split('\n').Length;
    public string InspectorCodeSubHeader => $"{MimeLabel} · UTF-8 · {LineCount} 行";
    public bool IsSecondaryFormatBadge => ShortFormatBadge is "PNG" or "SQL" or "CODE";
    public bool IsTertiaryFormatBadge => ShortFormatBadge is "JSON" or "CMD" or "HDROP" or "同步";
    public bool IsPrimaryFormatBadge => IsSelectedInList && ShortFormatBadge is "JSON" or "SQL";
    public bool IsMonoPreview => IsCodeOrCli || ShortFormatBadge is "SQL" or "JSON" or "CMD" or "XAML" or "同步";
    public string LeadingIconKey => IsFromLan
        ? "IconLan"
        : (IsPinned
            ? "IconKeep"
            : (Model.SemanticKind switch
            {
                SemanticClipKind.Json => "IconDataObject",
                SemanticClipKind.Cli => "IconTerminal",
                SemanticClipKind.Code => "IconCode",
                SemanticClipKind.Files => "IconFolder",
                SemanticClipKind.Image => "IconImage",
                _ => "IconDescription"
            }));

    public string TitleLine { get; }
    public string SubtitleLine { get; }
    public string SingleLineSummary { get; }
    public string PreviewText => Model.PreviewText;
    public string FullText => Model.TextContent ?? Model.PreviewText;
    public IReadOnlyList<string> FilePaths => Model.FilePaths;
    public string SourceApp => string.IsNullOrWhiteSpace(Model.SourceApp) ? "系统剪贴板" : Model.SourceApp!;
    public string RelativeTime { get; }
    public string CreatedAtDisplay => Model.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
    public string SizeLabel => ClipboardConverters.FormatByteSize(Model.ByteSize);
    public string CharOrSizeLabel => IsImage
        ? (ImageDimensionsLabel is not null ? $"{ImageDimensionsLabel} · {SizeLabel}" : SizeLabel)
        : $"{FullText.Length} 字符";
    public string? ImageDimensionsLabel => Model.ImageWidth is > 0 && Model.ImageHeight is > 0
        ? $"{Model.ImageWidth} × {Model.ImageHeight}"
        : null;

    public bool IsText => Model.ContentType == ClipboardContentType.Text;
    public bool IsImage => Model.ContentType == ClipboardContentType.Image;
    public bool IsFiles => Model.ContentType == ClipboardContentType.Files;
    public bool IsCodeOrCli => Model.SemanticKind is SemanticClipKind.Json or SemanticClipKind.Code or SemanticClipKind.Cli;
    public bool IsLink => Model.SemanticKind == SemanticClipKind.Link;
    public bool IsPlainTextBody => IsText && !IsCodeOrCli;
    public bool IsPinned => Model.IsPinned;
    public bool HasRichFormats => Model.HasRichFormats;
    public string RichFormatBadgeLabel
    {
        get
        {
            var hasHtml = Model.AvailableFormats.Any(f => string.Equals(f, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase));
            var hasRtf = Model.AvailableFormats.Any(f => string.Equals(f, ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase));
            if (hasHtml && hasRtf) return "HTML+RTF";
            if (hasHtml) return "HTML";
            if (hasRtf) return "RTF";
            return string.Empty;
        }
    }
    public bool NeverAutoDelete => Model.NeverAutoDelete;
    public string? HotkeyGesture => Model.HotkeyGesture;
    public bool HasHotkey => Model.HasHotkey;
    public bool IsCleanupProtected => Model.IsCleanupProtected;
    public string CleanupProtectionLabel => Model.NeverAutoDelete
        ? "已开启永不自动删除"
        : (Model.HasHotkey
            ? $"专属热键 {Model.HotkeyGesture}（免清理）"
            : (Model.IsPinned
                ? "已固定（免清理）"
                : (HasGroup ? "已分组（免清理）" : "随上限自动清理")));
    public string NeverAutoDeleteToggleLabel => Model.NeverAutoDelete ? "已保护" : "未开启";
    public string? FullImagePath => _fullImagePath;
    public string FileCountLabel => $"{Model.FilePaths.Count} 个项目";
    public int PasteCount => Model.PasteCount;
    public string PasteCountDisplay => $"{Model.PasteCount} 次";

    public long? GroupId => Model.GroupId;
    public string? GroupName => Model.GroupName;
    public bool HasGroup => !string.IsNullOrWhiteSpace(Model.GroupName);

    public int QuickIndex { get; }
    public bool HasQuickIndex => QuickIndex is >= 1 and <= 9;
    public string QuickIndexLabel => HasQuickIndex ? $"Ctrl+{QuickIndex}" : string.Empty;
    public string CompactShortcutLabel => HasQuickIndex ? $"^{QuickIndex}" : string.Empty;
    public string ShortcutWithPinStatus => HasQuickIndex
        ? (IsPinned ? $"^{QuickIndex} (已固定)" : $"^{QuickIndex}")
        : (IsPinned ? "已固定" : "—");

    public string SourceAndKindLine => IsImage && ImageDimensionsLabel is not null
        ? $"{SourceApp} · {ImageDimensionsLabel}"
        : $"{SourceApp} · {SemanticBadgeLabel}";

    public string InspectorMetaLine => $"{SourceApp} · {RelativeTime} · {CharOrSizeLabel}";

    public Bitmap? Thumbnail
    {
        get
        {
            if (!_thumbnailLoaded)
            {
                _thumbnailLoaded = true;
                _thumbnail = TryLoadBitmap(_fullImagePath, decodeWidth: 220);
            }

            return _thumbnail;
        }
    }

    public Bitmap? FullImage
    {
        get
        {
            if (!_fullImageLoaded)
            {
                _fullImageLoaded = true;
                _fullImage = TryLoadBitmap(_fullImagePath, decodeWidth: 760);
            }

            return _fullImage;
        }
    }

    public ClipboardEntryViewModel(ClipboardEntry model, string? fullImagePath, int quickIndex, DateTimeOffset nowUtc)
    {
        Model = model;
        _fullImagePath = fullImagePath;
        QuickIndex = quickIndex;
        RelativeTime = ClipboardConverters.FormatRelativeTime(model.LastUsedAtUtc, nowUtc);

        if (model.ContentType == ClipboardContentType.Text && !string.IsNullOrWhiteSpace(model.TextContent))
        {
            var lines = model.TextContent
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .ToArray();

            TitleLine = lines.Length > 0 ? lines[0] : model.PreviewText;
            SubtitleLine = lines.Length > 1 ? lines[1] : model.PreviewText;
            SingleLineSummary = string.Join(" ", lines.Take(2));
        }
        else
        {
            TitleLine = model.PreviewText;
            SubtitleLine = model.ContentType == ClipboardContentType.Files && model.FilePaths.Count > 0
                ? model.FilePaths[0]
                : model.PreviewText;
            SingleLineSummary = model.PreviewText;
        }
    }

    private static Bitmap? TryLoadBitmap(string? path, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Bitmap.DecodeToWidth(fs, decodeWidth);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _thumbnail?.Dispose();
        _thumbnail = null;
        _fullImage?.Dispose();
        _fullImage = null;
    }
}
