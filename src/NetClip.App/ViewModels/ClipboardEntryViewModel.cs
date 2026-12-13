using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class ClipboardEntryViewModel : ObservableObject, IDisposable
{
    private readonly string? _fullImagePath;
    private readonly DateTimeOffset _relativeTimeReferenceUtc;
    private Bitmap? _thumbnail;
    private Bitmap? _fullImage;
    private bool _thumbnailRequested;
    private bool _fullImageRequested;
    private LatexDetectionResult? _latexDetection;
    private ParsedUrlDetails? _parsedUrl;
    private bool _parsedUrlComputed;
    private IReadOnlyList<ParsedUrlDetails>? _extractedUrls;
    private string _shortFormatBadge;
    private readonly string _mimeLabel;
    private readonly bool _isSqlText;
    private readonly bool _isXmlMarkup;
    private bool _disposed;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedWithQuickIndex))]
    [NotifyPropertyChangedFor(nameof(IsUnselectedWithQuickIndex))]
    [NotifyPropertyChangedFor(nameof(IsPrimaryFormatBadge))]
    private bool _isSelectedInList;

    public bool IsSelectedWithQuickIndex => IsSelectedInList && HasQuickIndexBadge;
    public bool IsUnselectedWithQuickIndex => !IsSelectedInList && HasQuickIndexBadge;

    public ClipboardEntry Model { get; }

    public long Id => Model.Id;
    public ClipboardContentType ContentType => Model.ContentType;
    public SemanticClipKind SemanticKind => Model.SemanticKind;
    public string SemanticBadgeLabel => ClipboardConverters.FormatSemanticBadgeLabel(Model.SemanticKind);
    public string ShortFormatBadge => _shortFormatBadge;
    public string MimeLabel => _mimeLabel;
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
            ? (ImageDimensionsLabel is not null
                ? Loc.F(LKeys.ClipItem_ScreenshotTitle, ImageDimensionsLabel)
                : ClipDisplayFormatter.Default.FormatSemanticTypeLabel(SemanticClipKind.Image))
            : (IsFiles
                ? $"{FileCountLabel} · {(Model.FilePaths.Count > 0 ? Path.GetFileName(Model.FilePaths[0]) : Loc.T(LKeys.ClipItem_FileListFallback))}"
                : TitleLine));
    public string QuickPasteMetaLine
    {
        get
        {
            var parts = new List<string>(5);
            if (IsFromLan && !string.IsNullOrWhiteSpace(OriginDeviceName))
            {
                parts.Add(string.IsNullOrWhiteSpace(OriginDeviceIp)
                    ? Loc.F(LKeys.ClipItem_FromLan, OriginDeviceName)
                    : Loc.F(LKeys.ClipItem_FromLanWithIp, OriginDeviceName, OriginDeviceIp));
            }
            else
            {
                parts.Add(SourceApp);
            }

            if (HasGroup) parts.Add(Loc.F(LKeys.ClipItem_GroupTag, GroupName ?? string.Empty));
            parts.Add(TimeOnlyDisplay);
            parts.Add(SizeLabel);
            if (PasteCount > 0) parts.Add(Loc.F(LKeys.ClipItem_PastedTimes, PasteCount));
            return string.Join(" · ", parts);
        }
    }
    public string WorkbenchMetaLeft => HasGroup ? $"{SourceApp} · {GroupName}" : SourceApp;
    public string WorkbenchMetaRight => $"{TimeOnlyDisplay} · {SizeLabel}";
    public string SizeAndPasteCount => Loc.F(LKeys.ClipItem_SizeAndPastes, SizeLabel, PasteCount);
    public int LineCount { get; }
    public string InspectorCodeSubHeader => Loc.F(LKeys.ClipItem_CodeSubHeader, MimeLabel, LineCount);
    public bool IsSecondaryFormatBadge => !IsFromLan && (IsImage || _isSqlText || Model.SemanticKind is SemanticClipKind.Code or SemanticClipKind.Latex);
    public bool IsTertiaryFormatBadge => IsFromLan || IsFiles || Model.SemanticKind is SemanticClipKind.Json or SemanticClipKind.Cli or SemanticClipKind.Link;
    public bool IsPrimaryFormatBadge => IsSelectedInList && !IsFromLan && (_isSqlText || Model.SemanticKind is SemanticClipKind.Json or SemanticClipKind.Latex);
    public bool IsMonoPreview => IsCodeOrCli || IsLatex || IsFromLan || _isSqlText || _isXmlMarkup;
    public string LeadingIconKey => IsFromLan
        ? "IconLan"
        : (IsPinned
            ? "IconKeep"
            : (Model.SemanticKind switch
            {
                SemanticClipKind.Json => "IconDataObject",
                SemanticClipKind.Cli => "IconTerminal",
                SemanticClipKind.Code => "IconCode",
                SemanticClipKind.Link => "IconLink",
                SemanticClipKind.Latex => "IconFunctions",
                SemanticClipKind.Files => "IconFolder",
                SemanticClipKind.Image => "IconImage",
                _ => "IconDescription"
            }));

    public string TitleLine { get; }
    public string SubtitleLine { get; }
    public string SingleLineSummary { get; }
    public string MultiLineSummary { get; }
    private int _quickPasteSummaryMaxLines = AppSettings.DefaultQuickPasteSummaryMaxLines;
    public string QuickPasteDisplaySummary => _quickPasteSummaryMaxLines > 1 ? MultiLineSummary : SingleLineSummary;
    public string PreviewText => Model.PreviewText;
    public string FullText => Model.TextContent ?? Model.PreviewText;
    public string HoverTooltipText => FullText.Length <= 500
        ? FullText
        : string.Concat(FullText.AsSpan(0, 500), "…");
    public IReadOnlyList<string> FilePaths => Model.FilePaths;
    public string SourceApp => string.IsNullOrWhiteSpace(Model.SourceApp) ? Loc.T(LKeys.ClipItem_SystemClipboard) : Model.SourceApp!;
    public string RelativeTime => ClipboardConverters.FormatRelativeTime(Model.LastUsedAtUtc, _relativeTimeReferenceUtc);
    public string CreatedAtDisplay => Model.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
    public string SizeLabel => ClipboardConverters.FormatByteSize(Model.ByteSize);
    public string CharOrSizeLabel => IsImage
        ? (ImageDimensionsLabel is not null ? $"{ImageDimensionsLabel} · {SizeLabel}" : SizeLabel)
        : Loc.F(LKeys.Editor_CharCount, FullText.Length);
    public string? ImageDimensionsLabel => Model.ImageWidth is > 0 && Model.ImageHeight is > 0
        ? $"{Model.ImageWidth} × {Model.ImageHeight}"
        : null;

    public bool IsText => Model.ContentType == ClipboardContentType.Text;
    public bool IsImage => Model.ContentType == ClipboardContentType.Image;
    public bool IsFiles => Model.ContentType == ClipboardContentType.Files;
    public bool IsCodeOrCli => Model.SemanticKind is SemanticClipKind.Json or SemanticClipKind.Code or SemanticClipKind.Cli;
    public bool IsLink => Model.SemanticKind == SemanticClipKind.Link;
    public bool IsLatex => Model.SemanticKind == SemanticClipKind.Latex;
    public LatexDetectionResult LatexDetection => _latexDetection ??= IsText
        ? LatexFormulaDetector.Analyze(FullText, autoDetectBareLatex: true)
        : LatexDetectionResult.Empty;
    public bool HasEmbeddedLatex => IsText && !IsLatex && LatexDetection.MatchKind == LatexMatchKind.EmbeddedInText;
    public int EmbeddedLatexCount => HasEmbeddedLatex ? LatexDetection.FormulaCount : 0;
    public bool HasAnyLatex => IsLatex || HasEmbeddedLatex;
    public string PrimaryLatexExpression
    {
        get
        {
            var seg = LatexDetection.Segments.FirstOrDefault(s => s.IsFormula);
            return seg?.NormalizedFormula ?? LatexNormalizer.StripDelimiters(FullText);
        }
    }
    public bool IsPrimaryLatexDisplayMode
    {
        get
        {
            var seg = LatexDetection.Segments.FirstOrDefault(s => s.IsFormula);
            return seg?.IsDisplayMode ?? true;
        }
    }
    public bool IsPlainTextBody => IsText && !IsCodeOrCli;
    public string? DetectedColorHex { get; }
    public bool HasDetectedColor => !string.IsNullOrEmpty(DetectedColorHex);
    public string? DetectedUrl { get; }
    public bool HasOpenableUrl => !string.IsNullOrEmpty(DetectedUrl);
    public ParsedUrlDetails? ParsedUrl
    {
        get
        {
            if (!_parsedUrlComputed)
            {
                _parsedUrlComputed = true;
                if (!string.IsNullOrEmpty(DetectedUrl) && UrlCanonicalizer.TryParse(DetectedUrl, out var parsed))
                {
                    _parsedUrl = parsed;
                }
            }

            return _parsedUrl;
        }
    }
    public IReadOnlyList<ParsedUrlDetails> ExtractedUrls => _extractedUrls ??=
        IsText && !HasOpenableUrl
            ? UrlExtractionHelper.ExtractUrls(FullText)
            : Array.Empty<ParsedUrlDetails>();
    public bool HasExtractedUrls => ExtractedUrls.Count > 0;
    public bool IsPinned => Model.IsPinned;
    public bool HasRichFormats => Model.HasRichFormats;
    public string RichFormatBadgeLabel => ClipDisplayFormatter.Default.FormatRichFormatBadge(Model);
    public bool NeverAutoDelete => Model.NeverAutoDelete;
    public string? HotkeyGesture => Model.HotkeyGesture;
    public bool HasHotkey => Model.HasHotkey;
    public bool IsCleanupProtected => Model.IsCleanupProtected;
    public string CleanupProtectionLabel => Model.NeverAutoDelete
        ? Loc.T(LKeys.ClipItem_ProtectNeverDelete)
        : (Model.HasHotkey
            ? Loc.F(LKeys.ClipItem_ProtectHotkey, Model.HotkeyGesture ?? string.Empty)
            : (Model.IsPinned
                ? Loc.T(LKeys.ClipItem_ProtectPinned)
                : (HasGroup ? Loc.T(LKeys.ClipItem_ProtectGrouped) : Loc.T(LKeys.ClipItem_ProtectNormal))));
    public string NeverAutoDeleteToggleLabel => Model.NeverAutoDelete
        ? Loc.T(LKeys.ClipItem_ProtectedShort)
        : Loc.T(LKeys.ClipItem_NotEnabledShort);
    public string? FullImagePath => _fullImagePath;
    public string FileCountLabel => Loc.F(LKeys.ClipItem_FileCount, Model.FilePaths.Count);
    public int PasteCount => Model.PasteCount;
    public string PasteCountDisplay => Loc.F(LKeys.ClipItem_PasteCountShort, Model.PasteCount);

    public long? GroupId => Model.GroupId;
    public string? GroupName => Model.GroupName;
    public bool HasGroup => !string.IsNullOrWhiteSpace(Model.GroupName);

    private string _quickPasteRange = HotkeyParser.QuickPasteRangeCtrl;
    private bool _singleDigitQuickPaste = true;

    public int QuickIndex { get; }
    public bool HasQuickIndex => QuickIndex is >= 1 and <= 9;
    public bool HasQuickIndexBadge => HasQuickIndex && !string.IsNullOrEmpty(QuickIndexLabel);
    public string QuickIndexLabel => HotkeyParser.FormatQuickIndexLabel(_quickPasteRange, QuickIndex, _singleDigitQuickPaste);
    public string CompactShortcutLabel => HotkeyParser.FormatCompactQuickIndexLabel(_quickPasteRange, QuickIndex, _singleDigitQuickPaste);
    public string ShortcutWithPinStatus => HasQuickIndexBadge
        ? (IsPinned ? Loc.F(LKeys.ClipItem_ShortcutPinned, CompactShortcutLabel) : CompactShortcutLabel)
        : (IsPinned ? Loc.T(LKeys.ClipItem_PinnedShort) : "—");

    public void RefreshLocalization()
    {
        _shortFormatBadge = NetClip.App.Services.ImageInspectionHelper.DetectShortFormatBadge(Model);

        OnPropertyChanged(nameof(SemanticBadgeLabel));
        OnPropertyChanged(nameof(ShortFormatBadge));
        OnPropertyChanged(nameof(RichFormatBadgeLabel));
        OnPropertyChanged(nameof(MimeLabel));
        OnPropertyChanged(nameof(WorkbenchDisplayTitle));
        OnPropertyChanged(nameof(QuickPasteMetaLine));
        OnPropertyChanged(nameof(WorkbenchMetaLeft));
        OnPropertyChanged(nameof(WorkbenchMetaRight));
        OnPropertyChanged(nameof(SizeAndPasteCount));
        OnPropertyChanged(nameof(InspectorCodeSubHeader));
        OnPropertyChanged(nameof(SourceApp));
        OnPropertyChanged(nameof(RelativeTime));
        OnPropertyChanged(nameof(CharOrSizeLabel));
        OnPropertyChanged(nameof(CleanupProtectionLabel));
        OnPropertyChanged(nameof(NeverAutoDeleteToggleLabel));
        OnPropertyChanged(nameof(FileCountLabel));
        OnPropertyChanged(nameof(PasteCountDisplay));
        OnPropertyChanged(nameof(ShortcutWithPinStatus));
        OnPropertyChanged(nameof(SourceAndKindLine));
        OnPropertyChanged(nameof(InspectorMetaLine));
    }

    public void UpdateQuickPasteSummaryLines(int maxLines)
    {
        var clamped = Math.Clamp(
            maxLines,
            AppSettings.MinQuickPasteSummaryMaxLines,
            AppSettings.MaxQuickPasteSummaryMaxLines);
        if (_quickPasteSummaryMaxLines == clamped)
        {
            return;
        }

        _quickPasteSummaryMaxLines = clamped;
        OnPropertyChanged(nameof(QuickPasteDisplaySummary));
    }

    public void UpdateQuickIndexFormat(string? quickPasteRange, bool singleDigitQuickPaste)
    {
        var normalized = HotkeyParser.NormalizeQuickPasteRange(quickPasteRange);
        if (string.Equals(_quickPasteRange, normalized, StringComparison.Ordinal) &&
            _singleDigitQuickPaste == singleDigitQuickPaste)
        {
            return;
        }

        _quickPasteRange = normalized;
        _singleDigitQuickPaste = singleDigitQuickPaste;
        OnPropertyChanged(nameof(QuickIndexLabel));
        OnPropertyChanged(nameof(CompactShortcutLabel));
        OnPropertyChanged(nameof(ShortcutWithPinStatus));
        OnPropertyChanged(nameof(HasQuickIndexBadge));
        OnPropertyChanged(nameof(IsSelectedWithQuickIndex));
        OnPropertyChanged(nameof(IsUnselectedWithQuickIndex));
    }

    public string SourceAndKindLine => IsImage && ImageDimensionsLabel is not null
        ? $"{SourceApp} · {ImageDimensionsLabel}"
        : $"{SourceApp} · {SemanticBadgeLabel}";

    public string InspectorMetaLine => $"{SourceApp} · {RelativeTime} · {CharOrSizeLabel}";

    public Bitmap? Thumbnail
    {
        get
        {
            if (_thumbnail is not null) return _thumbnail;
            if (string.IsNullOrWhiteSpace(_fullImagePath) || _disposed) return null;

            var cached = AsyncBitmapCache.Shared.TryGetCached(_fullImagePath, decodeWidth: 220);
            if (cached is not null)
            {
                _thumbnail = cached;
                return _thumbnail;
            }

            if (!_thumbnailRequested)
            {
                _thumbnailRequested = true;
                _ = LoadBitmapAsync(decodeWidth: 220, isThumbnail: true);
            }

            return _thumbnail;
        }
    }

    public Bitmap? FullImage
    {
        get
        {
            if (_fullImage is not null) return _fullImage;
            if (string.IsNullOrWhiteSpace(_fullImagePath) || _disposed) return null;

            var cached = AsyncBitmapCache.Shared.TryGetCached(_fullImagePath, decodeWidth: 760);
            if (cached is not null)
            {
                _fullImage = cached;
                return _fullImage;
            }

            if (!_fullImageRequested)
            {
                _fullImageRequested = true;
                _ = LoadBitmapAsync(decodeWidth: 760, isThumbnail: false);
            }

            return _fullImage;
        }
    }

    public ClipboardEntryViewModel(
        ClipboardEntry model,
        string? fullImagePath,
        int quickIndex,
        DateTimeOffset nowUtc,
        string? quickPasteRange = null,
        bool singleDigitQuickPaste = true,
        int quickPasteSummaryMaxLines = AppSettings.DefaultQuickPasteSummaryMaxLines)
    {
        Model = model;
        _fullImagePath = fullImagePath;
        QuickIndex = quickIndex;
        _quickPasteRange = HotkeyParser.NormalizeQuickPasteRange(quickPasteRange);
        _singleDigitQuickPaste = singleDigitQuickPaste;
        _quickPasteSummaryMaxLines = Math.Clamp(
            quickPasteSummaryMaxLines,
            AppSettings.MinQuickPasteSummaryMaxLines,
            AppSettings.MaxQuickPasteSummaryMaxLines);
        _relativeTimeReferenceUtc = nowUtc;
        var trimmedText = model.TextContent.AsSpan().TrimStart();
        _isSqlText = NetClip.App.Services.ImageInspectionHelper.LooksLikeSql(trimmedText);
        _isXmlMarkup = !trimmedText.IsEmpty &&
                       trimmedText[0] == '<' &&
                       trimmedText.Slice(0, Math.Min(trimmedText.Length, 512)).Contains("Window", StringComparison.OrdinalIgnoreCase);
        _shortFormatBadge = NetClip.App.Services.ImageInspectionHelper.DetectShortFormatBadge(model);
        _mimeLabel = NetClip.App.Services.ImageInspectionHelper.DetectMimeLabel(model);

        var fullText = model.TextContent ?? model.PreviewText;
        LineCount = CountLinesFast(fullText);

        if (model.ContentType == ClipboardContentType.Text && !string.IsNullOrWhiteSpace(model.TextContent))
        {
            ExtractSummaryLines(model.TextContent, model.PreviewText, out var first, out var second, out var summary, out var multiLine);
            TitleLine = first;
            SubtitleLine = second;
            SingleLineSummary = summary;
            MultiLineSummary = multiLine;
            DetectedColorHex = TryDetectColorHex(model.TextContent);
            DetectedUrl = TryDetectOpenableUrl(model.TextContent);
        }
        else
        {
            TitleLine = model.PreviewText;
            SubtitleLine = model.ContentType == ClipboardContentType.Files && model.FilePaths.Count > 0
                ? model.FilePaths[0]
                : model.PreviewText;
            SingleLineSummary = model.PreviewText;
            MultiLineSummary = model.ContentType == ClipboardContentType.Files && model.FilePaths.Count > 1
                ? string.Join('\n', model.FilePaths.Take(4))
                : model.PreviewText;
        }
    }

    private async Task LoadBitmapAsync(int decodeWidth, bool isThumbnail)
    {
        var bmp = await AsyncBitmapCache.Shared.LoadAsync(_fullImagePath, decodeWidth).ConfigureAwait(false);
        if (bmp is null || _disposed) return;

        void Apply()
        {
            if (_disposed) return;
            if (isThumbnail)
            {
                _thumbnail = bmp;
                OnPropertyChanged(nameof(Thumbnail));
            }
            else
            {
                _fullImage = bmp;
                OnPropertyChanged(nameof(FullImage));
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.UIThread.Post(Apply);
        }
    }

    private static int CountLinesFast(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var span = text.AsSpan();
        var count = 1;
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == '\n') count++;
        }

        return count;
    }

    private static void ExtractSummaryLines(
        string text,
        string fallback,
        out string firstLine,
        out string secondLine,
        out string summary,
        out string multiLineSummary)
    {
        firstLine = fallback;
        secondLine = fallback;
        var collected = new List<string>(4);
        var span = text.AsSpan();
        var pos = 0;

        while (pos < span.Length && collected.Count < 4)
        {
            var end = pos;
            while (end < span.Length && span[end] != '\n' && span[end] != '\r')
            {
                end++;
            }

            var slice = span.Slice(pos, end - pos).Trim();
            if (!slice.IsEmpty)
            {
                var capped = slice.Length > 200 ? slice.Slice(0, 200).ToString() : slice.ToString();
                collected.Add(capped);
            }

            pos = end;
            if (pos < span.Length && span[pos] == '\r') pos++;
            if (pos < span.Length && span[pos] == '\n') pos++;
        }

        if (collected.Count == 0)
        {
            firstLine = fallback;
            secondLine = fallback;
            summary = fallback;
            multiLineSummary = fallback;
            return;
        }

        firstLine = collected[0];
        secondLine = collected.Count > 1 ? collected[1] : firstLine;
        summary = collected.Count > 1 ? $"{firstLine} {secondLine}" : firstLine;
        multiLineSummary = string.Join('\n', collected);
    }

    private static readonly Regex HexColorRegex = new(
        @"^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex RgbColorRegex = new(
        @"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(?:0|1|0?\.\d+))?\s*\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    public static string? TryDetectColorHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 48)
        {
            return null;
        }

        var trimmed = text.Trim();
        if (HexColorRegex.IsMatch(trimmed))
        {
            if (trimmed.Length == 4)
            {
                return $"#{trimmed[1]}{trimmed[1]}{trimmed[2]}{trimmed[2]}{trimmed[3]}{trimmed[3]}".ToUpperInvariant();
            }

            return trimmed.ToUpperInvariant();
        }

        var rgb = RgbColorRegex.Match(trimmed);
        if (rgb.Success &&
            int.TryParse(rgb.Groups[1].Value, out var r) && r <= 255 &&
            int.TryParse(rgb.Groups[2].Value, out var g) && g <= 255 &&
            int.TryParse(rgb.Groups[3].Value, out var b) && b <= 255)
        {
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        return null;
    }

    public static string? TryDetectOpenableUrl(string? text)
    {
        return UrlCanonicalizer.TryParse(text, out var details) && details is not null
            ? details.OriginalUrl
            : null;
    }

    public void Dispose()
    {
        _disposed = true;
        // Cached bitmaps are managed by AsyncBitmapCache; clear references cleanly without breaking bound views
        _thumbnail = null;
        _fullImage = null;
    }
}
