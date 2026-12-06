using System.Text;
using Bogus;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.TestKit.Builders;

/// <summary>
/// Deterministic Bogus-backed fluent builder for ClipboardEntry domain objects.
/// </summary>
public sealed class ClipboardEntryBuilder
{
    private static readonly DateTimeOffset DefaultTimestamp = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly Faker _faker;
    private long _id = 1;
    private ClipboardContentType _contentType = ClipboardContentType.Text;
    private SemanticClipKind _semanticKind = SemanticClipKind.Text;
    private string? _textContent;
    private string? _previewText;
    private string? _contentHash;
    private string? _alias;
    private string? _imagePath;
    private int? _imageWidth;
    private int? _imageHeight;
    private IReadOnlyList<string> _filePaths = [];
    private IReadOnlyList<string> _availableFormats = [];
    private long? _byteSize;
    private string? _sourceApp = "Code.exe";
    private bool _isFromLan;
    private bool _allowLanBroadcast = true;
    private bool _isSensitive;
    private string? _originDeviceName;
    private string? _originDeviceIp;
    private bool _isPinned;
    private bool _neverAutoDelete;
    private string? _hotkeyGesture;
    private int _pasteCount;
    private long? _groupId;
    private string? _groupName;
    private DateTimeOffset _createdAtUtc = DefaultTimestamp;
    private DateTimeOffset _lastUsedAtUtc = DefaultTimestamp;

    public ClipboardEntryBuilder(int seed = 42)
    {
        _faker = new Faker("en") { Random = new Randomizer(seed) };
        _textContent = _faker.Lorem.Sentence();
    }

    public static ClipboardEntryBuilder Text(string content, int seed = 42)
        => new ClipboardEntryBuilder(seed).WithText(content);

    public static ClipboardEntryBuilder Code(string snippet = "public static int Add(int a, int b) => a + b;", int seed = 42)
        => new ClipboardEntryBuilder(seed)
            .WithText(snippet)
            .WithSemanticKind(SemanticClipKind.Code);

    public static ClipboardEntryBuilder Url(string url = "https://github.com/AvaloniaUI/Avalonia", int seed = 42)
        => new ClipboardEntryBuilder(seed)
            .WithText(url)
            .WithSemanticKind(SemanticClipKind.Link);

    public static ClipboardEntryBuilder Latex(string formula = @"$$\int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}$$", int seed = 42)
        => new ClipboardEntryBuilder(seed)
            .WithText(formula)
            .WithSemanticKind(SemanticClipKind.Latex);

    public static ClipboardEntryBuilder Image(string fileName = "a1b2c3.png", int width = 320, int height = 180, long byteSize = 4096, int seed = 42)
        => new ClipboardEntryBuilder(seed)
            .WithImage(fileName, width, height, byteSize);

    public static ClipboardEntryBuilder Files(params string[] paths)
        => new ClipboardEntryBuilder()
            .WithFiles(paths.Length > 0 ? paths : [@"C:\Temp\demo.txt"]);

    public ClipboardEntryBuilder WithId(long id) { _id = id; return this; }
    public ClipboardEntryBuilder WithText(string text) { _contentType = ClipboardContentType.Text; _textContent = text; return this; }
    public ClipboardEntryBuilder WithSemanticKind(SemanticClipKind kind) { _semanticKind = kind; return this; }
    public ClipboardEntryBuilder WithHash(string hash) { _contentHash = hash; return this; }
    public ClipboardEntryBuilder WithAlias(string alias) { _alias = alias; return this; }
    public ClipboardEntryBuilder WithSourceApp(string? sourceApp) { _sourceApp = sourceApp; return this; }
    public ClipboardEntryBuilder WithAvailableFormats(params string[] formats) { _availableFormats = formats; return this; }
    public ClipboardEntryBuilder WithHotkey(string gesture) { _hotkeyGesture = gesture; return this; }
    public ClipboardEntryBuilder WithGroup(long groupId, string groupName) { _groupId = groupId; _groupName = groupName; return this; }
    public ClipboardEntryBuilder WithTimestamps(DateTimeOffset createdUtc, DateTimeOffset? lastUsedUtc = null)
    {
        _createdAtUtc = createdUtc;
        _lastUsedAtUtc = lastUsedUtc ?? createdUtc;
        return this;
    }

    public ClipboardEntryBuilder WithImage(string fileName, int width, int height, long byteSize)
    {
        _contentType = ClipboardContentType.Image;
        _semanticKind = SemanticClipKind.Image;
        _textContent = null;
        _previewText = $"[图片 {width}x{height}]";
        _imagePath = fileName;
        _imageWidth = width;
        _imageHeight = height;
        _byteSize = byteSize;
        return this;
    }

    public ClipboardEntryBuilder WithFiles(IReadOnlyList<string> paths)
    {
        _contentType = ClipboardContentType.Files;
        _semanticKind = SemanticClipKind.Files;
        _filePaths = paths;
        _textContent = string.Join(Environment.NewLine, paths);
        _previewText = paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} 个文件";
        return this;
    }

    public ClipboardEntryBuilder Pinned(bool pinned = true) { _isPinned = pinned; return this; }
    public ClipboardEntryBuilder NeverAutoDelete(bool value = true) { _neverAutoDelete = value; return this; }
    public ClipboardEntryBuilder Sensitive(bool value = true) { _isSensitive = value; _allowLanBroadcast = !value; return this; }
    public ClipboardEntryBuilder WithPasteCount(int count) { _pasteCount = count; return this; }

    public ClipboardEntryBuilder FromLan(string deviceName = "DEV-PEER", string deviceIp = "192.168.1.42")
    {
        _isFromLan = true;
        _originDeviceName = deviceName;
        _originDeviceIp = deviceIp;
        return this;
    }

    public ClipboardEntry Build()
    {
        var text = _textContent;
        var hash = _contentHash ?? (_contentType switch
        {
            ClipboardContentType.Text => ContentHashHelper.ComputeTextHash(text ?? string.Empty),
            ClipboardContentType.Files => ContentHashHelper.ComputeFilesHash(_filePaths),
            _ => ContentHashHelper.ComputeTextHash(_imagePath ?? Guid.NewGuid().ToString("N"))
        });

        var size = _byteSize ?? (text is null ? 0L : Encoding.UTF8.GetByteCount(text));
        var preview = _previewText ?? (text ?? string.Empty);

        return new ClipboardEntry
        {
            Id = _id,
            ContentType = _contentType,
            SemanticKind = _semanticKind,
            ContentHash = hash,
            TextContent = text,
            PreviewText = preview,
            Alias = _alias,
            ImagePath = _imagePath,
            ImageWidth = _imageWidth,
            ImageHeight = _imageHeight,
            FilePaths = _filePaths,
            AvailableFormats = _availableFormats,
            ByteSize = size,
            SourceApp = _sourceApp,
            IsFromLan = _isFromLan,
            AllowLanBroadcast = _allowLanBroadcast,
            IsSensitive = _isSensitive,
            OriginDeviceName = _originDeviceName,
            OriginDeviceIp = _originDeviceIp,
            IsPinned = _isPinned,
            NeverAutoDelete = _neverAutoDelete,
            HotkeyGesture = _hotkeyGesture,
            PasteCount = _pasteCount,
            GroupId = _groupId,
            GroupName = _groupName,
            CreatedAtUtc = _createdAtUtc,
            LastUsedAtUtc = _lastUsedAtUtc
        };
    }
}
