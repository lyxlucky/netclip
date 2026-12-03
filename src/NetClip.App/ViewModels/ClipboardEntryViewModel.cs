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

    public ClipboardEntry Model { get; }

    public long Id => Model.Id;
    public ClipboardContentType ContentType => Model.ContentType;
    public SemanticClipKind SemanticKind => Model.SemanticKind;
    public string SemanticBadgeLabel => ClipboardConverters.FormatSemanticBadgeLabel(Model.SemanticKind);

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
