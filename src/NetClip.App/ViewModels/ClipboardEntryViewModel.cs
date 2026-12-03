using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.App.Converters;
using NetClip.Core.Models;
using NetClip.Core.Services;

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
    public string ContentEmoji { get; }
    public string CategoryLabel { get; }
    public string PreviewHeaderTitle => $"{ContentEmoji} {CategoryLabel}详情";
    public string SourceAppEmoji { get; }
    public string PreviewText => Model.PreviewText;
    public string FullText => Model.TextContent ?? Model.PreviewText;
    public IReadOnlyList<string> FilePaths => Model.FilePaths;
    public string SourceApp => string.IsNullOrWhiteSpace(Model.SourceApp) ? "系统剪贴板" : Model.SourceApp!;
    public string RelativeTime { get; }
    public string CreatedAtDisplay => Model.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string SizeLabel => ClipboardConverters.FormatByteSize(Model.ByteSize);
    public string? ImageDimensionsLabel => Model.ImageWidth is > 0 && Model.ImageHeight is > 0
        ? $"{Model.ImageWidth} × {Model.ImageHeight}"
        : null;

    public bool IsText => Model.ContentType == ClipboardContentType.Text;
    public bool IsImage => Model.ContentType == ClipboardContentType.Image;
    public bool IsFiles => Model.ContentType == ClipboardContentType.Files;
    public bool IsPinned => Model.IsPinned;

    public int QuickIndex { get; }
    public bool HasQuickIndex => QuickIndex is >= 1 and <= 9;
    public string QuickIndexLabel => HasQuickIndex ? QuickIndex.ToString() : string.Empty;

    public string MetadataLine
    {
        get
        {
            var parts = new List<string>(4) { $"{SourceAppEmoji} {SourceApp}", RelativeTime, CategoryLabel };
            if (IsImage && !string.IsNullOrWhiteSpace(ImageDimensionsLabel))
            {
                parts.Add(ImageDimensionsLabel!);
            }
            else if (IsFiles)
            {
                parts.Add($"{Model.FilePaths.Count} 项");
            }
            else
            {
                parts.Add(SizeLabel);
            }

            return string.Join(" · ", parts);
        }
    }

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
                _fullImage = TryLoadBitmap(_fullImagePath, decodeWidth: 720);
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

        var badge = EmojiBadgeResolver.ResolveContentBadge(model);
        ContentEmoji = badge.Emoji;
        CategoryLabel = badge.CategoryLabel;
        SourceAppEmoji = EmojiBadgeResolver.ResolveSourceAppEmoji(model.SourceApp);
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
