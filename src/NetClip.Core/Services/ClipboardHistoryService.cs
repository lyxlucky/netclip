using System.Text;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed class ClipboardHistoryService : IClipboardHistoryService
{
    private static readonly TimeSpan DefaultSuppressionWindow = TimeSpan.FromMilliseconds(1800);

    private readonly IClipboardRepository _repository;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IImageStorageService _imageStorage;
    private readonly IClipboardGateway _clipboardGateway;
    private readonly IForegroundWindowService _foregroundWindowService;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _captureGate = new(1, 1);

    private readonly object _suppressionLock = new();
    private string? _suppressedHash;
    private ClipboardContentType? _suppressedType;
    private DateTimeOffset _suppressionExpiresAtUtc;
    private DateTimeOffset? _pausedUntilUtc;

    public ClipboardHistoryService(
        IClipboardRepository repository,
        ISettingsRepository settingsRepository,
        IImageStorageService imageStorage,
        IClipboardGateway clipboardGateway,
        IForegroundWindowService foregroundWindowService,
        TimeProvider? timeProvider = null)
    {
        _repository = repository;
        _settingsRepository = settingsRepository;
        _imageStorage = imageStorage;
        _clipboardGateway = clipboardGateway;
        _foregroundWindowService = foregroundWindowService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler? HistoryChanged;
    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings CurrentSettings { get; private set; } = new();

    public DateTimeOffset? CapturePausedUntilUtc
    {
        get
        {
            if (_pausedUntilUtc.HasValue && _timeProvider.GetUtcNow() >= _pausedUntilUtc.Value)
            {
                _pausedUntilUtc = null;
            }

            return _pausedUntilUtc;
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _repository.InitializeAsync(ct).ConfigureAwait(false);
        CurrentSettings = await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
    }

    public void PauseCaptureFor(TimeSpan duration)
    {
        _pausedUntilUtc = _timeProvider.GetUtcNow().Add(duration);
        SettingsChanged?.Invoke(this, CurrentSettings);
    }

    public void ResumeTemporaryPause()
    {
        _pausedUntilUtc = null;
        SettingsChanged?.Invoke(this, CurrentSettings);
    }

    public async Task<ClipboardEntry?> CaptureCurrentClipboardAsync(CancellationToken ct = default)
    {
        if (!CurrentSettings.CaptureEnabled || CapturePausedUntilUtc.HasValue)
        {
            return null;
        }

        await _captureGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!CurrentSettings.CaptureEnabled || CapturePausedUntilUtc.HasValue)
            {
                return null;
            }

            var sourceApp = _foregroundWindowService.GetForegroundProcessName();
            if (IsIgnoredApp(sourceApp))
            {
                return null;
            }

            var payload = await _clipboardGateway.ReadAsync(ct).ConfigureAwait(false);
            if (payload is null || payload.IsEmpty)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(payload.SourceApp) && !string.IsNullOrWhiteSpace(sourceApp))
            {
                payload = payload with { SourceApp = sourceApp };
            }

            var hash = ContentHashHelper.ComputeHash(payload);
            if (IsSuppressed(hash, payload.ContentType))
            {
                return null;
            }

            var now = _timeProvider.GetUtcNow();
            string? imagePath = null;
            string? textContent = payload.TextContent;
            long byteSize;

            switch (payload.ContentType)
            {
                case ClipboardContentType.Text:
                    byteSize = Encoding.UTF8.GetByteCount(payload.TextContent ?? string.Empty);
                    break;
                case ClipboardContentType.Image:
                    imagePath = await _imageStorage.SavePngAsync(hash, payload.ImagePngBytes!, ct).ConfigureAwait(false);
                    byteSize = payload.ImagePngBytes!.Length;
                    break;
                case ClipboardContentType.Files:
                    textContent = string.Join('\n', payload.FilePaths);
                    byteSize = Encoding.UTF8.GetByteCount(textContent);
                    break;
                default:
                    return null;
            }

            var semanticKind = SemanticClassifier.Classify(payload.ContentType, textContent);
            var rules = await _repository.GetAutoRulesAsync(ct).ConfigureAwait(false);
            var matchedGroupId = SemanticClassifier.MatchAutoRule(rules, payload, semanticKind);

            var entry = new ClipboardEntry
            {
                ContentType = payload.ContentType,
                SemanticKind = semanticKind,
                ContentHash = hash,
                TextContent = textContent,
                PreviewText = ContentHashHelper.BuildPreviewText(payload),
                ImagePath = imagePath,
                ImageWidth = payload.ImageWidth,
                ImageHeight = payload.ImageHeight,
                FilePaths = payload.FilePaths,
                ByteSize = byteSize,
                SourceApp = payload.SourceApp,
                IsPinned = false,
                PasteCount = 0,
                GroupId = matchedGroupId,
                CreatedAtUtc = now,
                LastUsedAtUtc = now
            };

            var saved = await _repository.UpsertAsync(entry, ct).ConfigureAwait(false);

            var removedImagePaths = await _repository
                .PruneOverflowAsync(Math.Max(10, CurrentSettings.MaxHistoryItems), ct)
                .ConfigureAwait(false);
            await CleanupImagesAsync(removedImagePaths, ct).ConfigureAwait(false);

            HistoryChanged?.Invoke(this, EventArgs.Empty);
            return saved;
        }
        finally
        {
            _captureGate.Release();
        }
    }

    public Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default)
        => _repository.QueryAsync(query, ct);

    public Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default)
        => _repository.GetStatsAsync(ct);

    public async Task<bool> CopyToClipboardAsync(ClipboardEntry entry, bool countAsPaste = true, CancellationToken ct = default)
    {
        byte[]? imageBytes = null;
        if (entry.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(entry.ImagePath))
        {
            imageBytes = await _imageStorage.ReadPngAsync(entry.ImagePath, ct).ConfigureAwait(false);
            if (imageBytes is null || imageBytes.Length == 0)
            {
                return false;
            }
        }

        SuppressNextCapture(entry.ContentHash, entry.ContentType, DefaultSuppressionWindow);

        var ok = await _clipboardGateway.WriteAsync(entry, imageBytes, ct).ConfigureAwait(false);
        if (!ok)
        {
            ClearSuppression();
            return false;
        }

        await _repository.TouchLastUsedAsync(entry.Id, _timeProvider.GetUtcNow(), countAsPaste, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task<ClipboardEntry?> UpdateEntryContentAsync(long id, string newContent, CancellationToken ct = default)
    {
        var existing = await _repository.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        ClipboardEntry? updated;
        if (existing.ContentType == ClipboardContentType.Text)
        {
            if (string.IsNullOrWhiteSpace(newContent))
            {
                return null;
            }

            var payload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = newContent
            };
            var newHash = ContentHashHelper.ComputeTextHash(newContent);
            var newPreview = ContentHashHelper.BuildPreviewText(payload);
            var newSize = Encoding.UTF8.GetByteCount(newContent);
            var newKind = SemanticClassifier.Classify(ClipboardContentType.Text, newContent);
            updated = await _repository.UpdateTextEntryAsync(
                id,
                newContent,
                newPreview,
                newHash,
                newKind,
                newSize,
                _timeProvider.GetUtcNow(),
                ct).ConfigureAwait(false);
        }
        else
        {
            var trimmed = newContent.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return null;
            }

            updated = await _repository.UpdatePreviewTextAsync(id, trimmed, ct).ConfigureAwait(false);
        }

        if (updated is not null)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        return updated;
    }

    public async Task TogglePinAsync(long id, bool isPinned, CancellationToken ct = default)
    {
        await _repository.SetPinnedAsync(id, isPinned, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task AssignGroupAsync(long entryId, long? groupId, CancellationToken ct = default)
    {
        await _repository.SetGroupAsync(entryId, groupId, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var imagePath = await _repository.DeleteAsync(id, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            await CleanupImagesAsync(new[] { imagePath }, ct).ConfigureAwait(false);
        }

        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<int> ClearUnpinnedAsync(CancellationToken ct = default)
    {
        var (deletedCount, removedImages) = await _repository.ClearUnpinnedAsync(ct).ConfigureAwait(false);
        await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return deletedCount;
    }

    public async Task UpdateSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        var normalized = settings with
        {
            MaxHistoryItems = Math.Clamp(settings.MaxHistoryItems, 20, 10000),
            WindowOpacityPercent = Math.Clamp(settings.WindowOpacityPercent, 60, 100),
            HotkeyKey = string.IsNullOrWhiteSpace(settings.HotkeyKey) ? "V" : settings.HotkeyKey.Trim().ToUpperInvariant(),
            IgnoredApps = settings.IgnoredApps
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
        };

        if (normalized.CaptureEnabled)
        {
            _pausedUntilUtc = null;
        }

        await _settingsRepository.SaveAsync(normalized, ct).ConfigureAwait(false);
        CurrentSettings = normalized;

        var removedImages = await _repository.PruneOverflowAsync(normalized.MaxHistoryItems, ct).ConfigureAwait(false);
        await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);

        SettingsChanged?.Invoke(this, normalized);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<ClipGroup>> GetGroupsAsync(CancellationToken ct = default)
        => _repository.GetGroupsAsync(ct);

    public async Task<ClipGroup> CreateGroupAsync(
        string name,
        string description,
        string iconKey = "folder",
        string accentKind = "secondary",
        CancellationToken ct = default)
    {
        var created = await _repository.CreateGroupAsync(name.Trim(), description.Trim(), iconKey, accentKind, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public async Task DeleteGroupAsync(long groupId, CancellationToken ct = default)
    {
        await _repository.DeleteGroupAsync(groupId, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<AutoRule>> GetAutoRulesAsync(CancellationToken ct = default)
        => _repository.GetAutoRulesAsync(ct);

    public async Task<AutoRule> CreateAutoRuleAsync(AutoRule rule, CancellationToken ct = default)
    {
        var created = await _repository.CreateAutoRuleAsync(rule, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public async Task ToggleAutoRuleAsync(long ruleId, bool isEnabled, CancellationToken ct = default)
    {
        await _repository.SetAutoRuleEnabledAsync(ruleId, isEnabled, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAutoRuleAsync(long ruleId, CancellationToken ct = default)
    {
        await _repository.DeleteAutoRuleAsync(ruleId, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool IsIgnoredApp(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        return CurrentSettings.IgnoredApps.Any(ignored =>
            string.Equals(ignored, clean, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ignored, processName, StringComparison.OrdinalIgnoreCase));
    }

    private void SuppressNextCapture(string contentHash, ClipboardContentType contentType, TimeSpan duration)
    {
        lock (_suppressionLock)
        {
            _suppressedHash = contentHash;
            _suppressedType = contentType;
            _suppressionExpiresAtUtc = _timeProvider.GetUtcNow().Add(duration);
        }
    }

    private void ClearSuppression()
    {
        lock (_suppressionLock)
        {
            _suppressedHash = null;
            _suppressedType = null;
            _suppressionExpiresAtUtc = DateTimeOffset.MinValue;
        }
    }

    private bool IsSuppressed(string contentHash, ClipboardContentType contentType)
    {
        lock (_suppressionLock)
        {
            if (_suppressedHash is null)
            {
                return false;
            }

            if (_timeProvider.GetUtcNow() > _suppressionExpiresAtUtc)
            {
                _suppressedHash = null;
                _suppressedType = null;
                return false;
            }

            if (string.Equals(_suppressedHash, contentHash, StringComparison.Ordinal))
            {
                return true;
            }

            if (contentType == ClipboardContentType.Image && _suppressedType == ClipboardContentType.Image)
            {
                _suppressedHash = null;
                _suppressedType = null;
                return true;
            }

            return false;
        }
    }

    private async Task CleanupImagesAsync(IEnumerable<string> imagePaths, CancellationToken ct)
    {
        foreach (var path in imagePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var stillReferenced = await _repository.IsImageReferencedAsync(path, ct).ConfigureAwait(false);
            if (!stillReferenced)
            {
                _imageStorage.DeleteIfExists(path);
            }
        }
    }
}
