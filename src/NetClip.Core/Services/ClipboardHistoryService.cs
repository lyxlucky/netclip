using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed class ClipboardHistoryService : IClipboardHistoryService, IDisposable
{
    private static readonly TimeSpan DefaultSuppressionWindow = TimeSpan.FromMilliseconds(1800);
    private static readonly TimeSpan DuplicateNotificationDebounceWindow = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultUndoImageGracePeriod = TimeSpan.FromSeconds(6);

    private readonly IClipboardRepository _repository;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IImageStorageService _imageStorage;
    private readonly IClipboardGateway _clipboardGateway;
    private readonly IForegroundWindowService _foregroundWindowService;
    private readonly TimeProvider _timeProvider;
    private readonly IClipboardPrivacyInspector _privacyInspector;
    private readonly ILogger<ClipboardHistoryService> _logger;
    private readonly SemaphoreSlim _captureGate = new(1, 1);

    private readonly object _suppressionLock = new();
    private string? _suppressedHash;
    private ClipboardContentType? _suppressedType;
    private DateTimeOffset _suppressionExpiresAtUtc;

    private string? _lastCapturedHash;
    private string? _lastCapturedSourceApp;
    private DateTimeOffset _lastCapturedAtUtc;

    private readonly object _pauseLock = new();
    private DateTimeOffset? _pausedUntilUtc;
    private ITimer? _pauseResumeTimer;
    private ITimer? _autoExpireTimer;

    private readonly object _deferredImageLock = new();
    private readonly Dictionary<string, (Guid Token, ITimer Timer)> _deferredImageDeletes = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _statsGate = new();
    private Task<ClipboardStats>? _inFlightStatsTask;

    private bool _disposed;

    public ClipboardHistoryService(
        IClipboardRepository repository,
        ISettingsRepository settingsRepository,
        IImageStorageService imageStorage,
        IClipboardGateway clipboardGateway,
        IForegroundWindowService foregroundWindowService,
        TimeProvider? timeProvider = null,
        IClipboardPrivacyInspector? privacyInspector = null,
        ILogger<ClipboardHistoryService>? logger = null)
    {
        _repository = repository;
        _settingsRepository = settingsRepository;
        _imageStorage = imageStorage;
        _clipboardGateway = clipboardGateway;
        _foregroundWindowService = foregroundWindowService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _privacyInspector = privacyInspector ?? NullClipboardPrivacyInspector.Instance;
        _logger = logger ?? NullLogger<ClipboardHistoryService>.Instance;
    }

    public event EventHandler? HistoryChanged;
    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings CurrentSettings { get; private set; } = new();

    public DateTimeOffset? CapturePausedUntilUtc
    {
        get
        {
            lock (_pauseLock)
            {
                if (_pausedUntilUtc.HasValue && _timeProvider.GetUtcNow() >= _pausedUntilUtc.Value)
                {
                    _pausedUntilUtc = null;
                    _pauseResumeTimer?.Dispose();
                    _pauseResumeTimer = null;
                }

                return _pausedUntilUtc;
            }
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _repository.InitializeAsync(ct).ConfigureAwait(false);
        CurrentSettings = await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
        if (CurrentSettings.AutoExpireDays > 0)
        {
            var expired = await PruneExpiredAsync(ct).ConfigureAwait(false);
            if (expired > 0)
            {
                _logger.EntriesAutoExpired(expired, CurrentSettings.AutoExpireDays, "startup");
            }
        }

        EnsurePeriodicExpirationTimer(CurrentSettings.AutoExpireDays);

        _logger.HistoryServiceInitialized(
            CurrentSettings.MaxHistoryItems,
            CurrentSettings.MaxClipSizeMB,
            CurrentSettings.AutoExpireDays,
            CurrentSettings.CaptureEnabled);
    }

    public void PauseCaptureFor(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            ResumeTemporaryPause();
            return;
        }

        DateTimeOffset expiresAt;
        lock (_pauseLock)
        {
            if (_disposed)
            {
                return;
            }

            _pauseResumeTimer?.Dispose();
            expiresAt = _timeProvider.GetUtcNow().Add(duration);
            _pausedUntilUtc = expiresAt;
            _pauseResumeTimer = _timeProvider.CreateTimer(
                OnTemporaryPauseExpired,
                expiresAt,
                duration,
                Timeout.InfiniteTimeSpan);
        }

        _logger.CapturePausedTemporarily(duration.TotalMinutes, expiresAt);
        SettingsChanged?.Invoke(this, CurrentSettings);
    }

    public void ResumeTemporaryPause()
    {
        lock (_pauseLock)
        {
            _pausedUntilUtc = null;
            _pauseResumeTimer?.Dispose();
            _pauseResumeTimer = null;
        }

        _logger.CapturePauseCleared("manual");
        SettingsChanged?.Invoke(this, CurrentSettings);
    }

    public async Task<ClipboardEntry?> CaptureCurrentClipboardAsync(CancellationToken ct = default)
    {
        if (!CurrentSettings.CaptureEnabled || CapturePausedUntilUtc.HasValue)
        {
            return null;
        }

        var sw = Stopwatch.GetTimestamp();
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
                _logger.CaptureSkippedIgnoredApp(sourceApp ?? string.Empty);
                return null;
            }

            if (_privacyInspector.ShouldIgnoreCurrentClipboard(out var privacyReason))
            {
                _logger.CaptureSkippedPrivacyFormat(privacyReason ?? "unknown");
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

            string? textContent = payload.TextContent;
            long byteSize;

            switch (payload.ContentType)
            {
                case ClipboardContentType.Text:
                    byteSize = Encoding.UTF8.GetByteCount(payload.TextContent ?? string.Empty);
                    break;
                case ClipboardContentType.Image:
                    byteSize = payload.ImagePngBytes!.Length;
                    break;
                case ClipboardContentType.Files:
                    textContent = string.Join('\n', payload.FilePaths);
                    byteSize = Encoding.UTF8.GetByteCount(textContent);
                    break;
                default:
                    return null;
            }

            var maxBytes = CurrentSettings.MaxClipSizeBytes;
            if (byteSize > maxBytes)
            {
                _logger.CaptureSkippedSizeQuota(payload.ContentType.ToString(), byteSize, maxBytes);
                return null;
            }

            var hash = ContentHashHelper.ComputeHash(payload);
            if (IsSuppressed(hash, payload.ContentType))
            {
                _logger.CaptureSuppressedSelfWrite(payload.ContentType.ToString(), LogCorrelation.Hash8(hash));
                return null;
            }

            var now = _timeProvider.GetUtcNow();
            if (!CurrentSettings.AutoDeduplicateAndPromote &&
                string.Equals(_lastCapturedHash, hash, StringComparison.Ordinal) &&
                string.Equals(_lastCapturedSourceApp ?? string.Empty, payload.SourceApp ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                (now - _lastCapturedAtUtc) < DuplicateNotificationDebounceWindow)
            {
                return null;
            }

            string? imagePath = null;
            if (payload.ContentType == ClipboardContentType.Image)
            {
                imagePath = await _imageStorage.SavePngAsync(hash, payload.ImagePngBytes!, ct).ConfigureAwait(false);
            }

            var semanticKind = SemanticClassifier.Classify(payload.ContentType, textContent, CurrentSettings.AutoDetectBareLatex);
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
                NeverAutoDelete = false,
                PasteCount = 0,
                GroupId = matchedGroupId,
                CreatedAtUtc = now,
                LastUsedAtUtc = now
            };

            var saved = await _repository
                .UpsertAsync(entry, promoteOnDuplicate: CurrentSettings.AutoDeduplicateAndPromote, ct)
                .ConfigureAwait(false);

            _lastCapturedHash = hash;
            _lastCapturedSourceApp = payload.SourceApp;
            _lastCapturedAtUtc = now;

            if (payload.ContentType == ClipboardContentType.Text)
            {
                var validFormats = new List<ClipboardFormatData>(payload.AdditionalFormats.Count);
                if (payload.AdditionalFormats.Count > 0)
                {
                    var remainingBudget = Math.Max(0, maxBytes - byteSize);
                    long formatsBytes = 0;
                    foreach (var fmt in payload.AdditionalFormats)
                    {
                        if (fmt.Data.Length == 0 || string.IsNullOrWhiteSpace(fmt.FormatName))
                        {
                            continue;
                        }

                        if (formatsBytes + fmt.Data.Length > remainingBudget)
                        {
                            _logger.CaptureSkippedSizeQuota($"RichFormat:{fmt.FormatName}", fmt.Data.Length, remainingBudget);
                            continue;
                        }

                        formatsBytes += fmt.Data.Length;
                        validFormats.Add(fmt);
                    }
                }

                if (validFormats.Count > 0)
                {
                    await _repository.SaveFormatsAsync(saved.Id, validFormats, ct).ConfigureAwait(false);
                    saved = await _repository.GetByIdAsync(saved.Id, ct).ConfigureAwait(false) ?? saved;
                }
                else if (saved.AvailableFormats.Count > 0)
                {
                    await _repository.SaveFormatsAsync(saved.Id, Array.Empty<ClipboardFormatData>(), ct).ConfigureAwait(false);
                    saved = await _repository.GetByIdAsync(saved.Id, ct).ConfigureAwait(false) ?? saved;
                }
            }

            var removedImagePaths = await _repository
                .PruneOverflowAsync(Math.Max(10, CurrentSettings.MaxHistoryItems), ct)
                .ConfigureAwait(false);
            await CleanupImagesAsync(removedImagePaths, ct).ConfigureAwait(false);

            _logger.ClipboardEntryCaptured(
                saved.Id,
                saved.ContentType.ToString(),
                saved.SemanticKind.ToString(),
                saved.ByteSize,
                LogCorrelation.Hash8(saved.ContentHash),
                saved.SourceApp ?? string.Empty,
                saved.GroupId,
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

            HistoryChanged?.Invoke(this, EventArgs.Empty);
            return saved with { AllowLanBroadcast = payload.AllowLanBroadcast };
        }
        finally
        {
            _captureGate.Release();
        }
    }

    public Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default)
        => _repository.QueryAsync(query, ct);

    public Task<IReadOnlyList<string>> GetTopSourceAppsAsync(int maxCount = 12, CancellationToken ct = default)
        => _repository.GetTopSourceAppsAsync(maxCount, ct);

    public Task<IReadOnlyList<ClipboardFormatData>> GetEntryFormatsAsync(long entryId, CancellationToken ct = default)
        => _repository.GetFormatsAsync(entryId, ct);

    public Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default)
    {
        Task<ClipboardStats> sharedTask;
        lock (_statsGate)
        {
            if (_inFlightStatsTask is null || _inFlightStatsTask.IsCompleted)
            {
                _inFlightStatsTask = ExecuteSharedStatsQueryAsync();
            }

            sharedTask = _inFlightStatsTask;
        }

        return ct.CanBeCanceled ? sharedTask.WaitAsync(ct) : sharedTask;
    }

    private async Task<ClipboardStats> ExecuteSharedStatsQueryAsync()
    {
        try
        {
            return await _repository.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_statsGate)
            {
                _inFlightStatsTask = null;
            }
        }
    }

    public async Task<bool> CopyToClipboardAsync(
        ClipboardEntry entry,
        bool countAsPaste = true,
        bool forcePlainText = false,
        string? textOverride = null,
        CancellationToken ct = default)
    {
        var effectiveEntry = entry;
        if (textOverride is not null)
        {
            effectiveEntry = entry with
            {
                ContentType = ClipboardContentType.Text,
                TextContent = textOverride,
                ContentHash = ContentHashHelper.ComputeTextHash(textOverride)
            };
        }

        byte[]? imageBytes = null;
        if (effectiveEntry.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(effectiveEntry.ImagePath))
        {
            imageBytes = await _imageStorage.ReadPngAsync(effectiveEntry.ImagePath, ct).ConfigureAwait(false);
            if (imageBytes is null || imageBytes.Length == 0)
            {
                _logger.StoredImageReadFailed(LogCorrelation.FileNameOnly(effectiveEntry.ImagePath), effectiveEntry.Id);
                return false;
            }
        }

        var asPlainText = forcePlainText || CurrentSettings.PasteAsPlainTextByDefault || textOverride is not null;
        IReadOnlyList<ClipboardFormatData>? richFormats = null;
        if (effectiveEntry.ContentType == ClipboardContentType.Text && !asPlainText)
        {
            richFormats = await _repository.GetFormatsAsync(entry.Id, ct).ConfigureAwait(false);
        }

        SuppressNextCapture(effectiveEntry.ContentHash, effectiveEntry.ContentType, DefaultSuppressionWindow);

        var ok = await _clipboardGateway.WriteAsync(effectiveEntry, imageBytes, richFormats, asPlainText, ct).ConfigureAwait(false);
        if (!ok)
        {
            ClearSuppression();
            _logger.ClipboardWritebackFailed(entry.Id, effectiveEntry.ContentType.ToString());
            return false;
        }

        await _repository.TouchLastUsedAsync(entry.Id, _timeProvider.GetUtcNow(), countAsPaste, ct).ConfigureAwait(false);
        _logger.EntryCopiedToClipboard(entry.Id, effectiveEntry.ContentType.ToString(), asPlainText, countAsPaste);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task<bool> CopyTransientTextAsync(string text, CancellationToken ct = default)
        => CopyTransientTextCoreAsync(text, isSensitive: false, ct);

    public Task<bool> CopySensitiveTransientTextAsync(string text, CancellationToken ct = default)
        => CopyTransientTextCoreAsync(text, isSensitive: true, ct);

    public async Task<bool> CopyTransientImageAsync(byte[] pngBytes, int width, int height, CancellationToken ct = default)
    {
        if (pngBytes is null || pngBytes.Length == 0 || width <= 0 || height <= 0)
        {
            return false;
        }

        var hash = ContentHashHelper.ComputeImageHash(pngBytes);
        var transient = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            SemanticKind = SemanticClipKind.Image,
            ContentHash = hash,
            PreviewText = $"LaTeX PNG ({width} × {height})",
            ImageWidth = width,
            ImageHeight = height,
            ByteSize = pngBytes.Length,
            AllowLanBroadcast = false
        };

        SuppressNextCapture(hash, ClipboardContentType.Image, DefaultSuppressionWindow);
        var ok = await _clipboardGateway.WriteAsync(transient, pngBytes, null, asPlainText: false, ct).ConfigureAwait(false);
        if (!ok)
        {
            ClearSuppression();
            _logger.ClipboardWritebackFailed(0, ClipboardContentType.Image.ToString());
        }

        return ok;
    }

    private async Task<bool> CopyTransientTextCoreAsync(string text, bool isSensitive, CancellationToken ct)
    {
        var hash = ContentHashHelper.ComputeTextHash(text);
        var transient = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = hash,
            TextContent = text,
            PreviewText = isSensitive ? "[Sensitive]" : text,
            AllowLanBroadcast = !isSensitive,
            IsSensitive = isSensitive
        };

        SuppressNextCapture(hash, ClipboardContentType.Text, DefaultSuppressionWindow);
        var ok = await _clipboardGateway.WriteAsync(transient, null, null, asPlainText: true, ct).ConfigureAwait(false);
        if (!ok)
        {
            ClearSuppression();
            _logger.TransientTextWriteFailed(text.Length);
        }

        return ok;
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

            var newSize = Encoding.UTF8.GetByteCount(newContent);
            if (newSize > CurrentSettings.MaxClipSizeBytes)
            {
                _logger.CaptureSkippedSizeQuota($"EditText:#{id}", newSize, CurrentSettings.MaxClipSizeBytes);
                return null;
            }

            var payload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = newContent
            };
            var newHash = ContentHashHelper.ComputeTextHash(newContent);
            var newPreview = ContentHashHelper.BuildPreviewText(payload);
            var newKind = SemanticClassifier.Classify(ClipboardContentType.Text, newContent, CurrentSettings.AutoDetectBareLatex);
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
            var trimmed = (newContent ?? string.Empty).Trim();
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

    public async Task<ClipboardEntry?> CreateManualTextClipAsync(
        string textContent,
        string? alias = null,
        long? groupId = null,
        bool isPinned = false,
        bool neverAutoDelete = false,
        string? hotkeyGesture = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(textContent))
        {
            return null;
        }

        var byteSize = Encoding.UTF8.GetByteCount(textContent);
        if (byteSize > CurrentSettings.MaxClipSizeBytes)
        {
            return null;
        }

        string? normalizedHotkey = null;
        if (!string.IsNullOrWhiteSpace(hotkeyGesture) && HotkeyParser.TryParseGesture(hotkeyGesture, out var mods, out var key))
        {
            normalizedHotkey = HotkeyParser.FormatGesture(mods, key);
        }

        var payload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = textContent,
            SourceApp = "NetClip"
        };

        var now = _timeProvider.GetUtcNow();
        var entry = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClassifier.Classify(ClipboardContentType.Text, textContent, CurrentSettings.AutoDetectBareLatex),
            ContentHash = ContentHashHelper.ComputeTextHash(textContent),
            TextContent = textContent,
            PreviewText = ContentHashHelper.BuildPreviewText(payload),
            Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim(),
            ByteSize = byteSize,
            SourceApp = "NetClip",
            IsPinned = isPinned,
            NeverAutoDelete = neverAutoDelete,
            HotkeyGesture = normalizedHotkey,
            GroupId = groupId,
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        };

        var saved = await _repository.UpsertAsync(entry, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(alias))
        {
            await _repository.SetAliasAsync(saved.Id, alias, ct).ConfigureAwait(false);
        }

        if (isPinned)
        {
            await _repository.SetPinnedAsync(saved.Id, true, ct).ConfigureAwait(false);
        }

        if (neverAutoDelete)
        {
            await _repository.SetNeverAutoDeleteAsync(saved.Id, true, ct).ConfigureAwait(false);
        }

        if (groupId.HasValue)
        {
            await _repository.SetGroupAsync(saved.Id, groupId, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(normalizedHotkey))
        {
            await _repository.SetHotkeyGestureAsync(saved.Id, normalizedHotkey, ct).ConfigureAwait(false);
        }

        var reloaded = await _repository.GetByIdAsync(saved.Id, ct).ConfigureAwait(false) ?? saved;
        var removedImagePaths = await _repository
            .PruneOverflowAsync(Math.Max(10, CurrentSettings.MaxHistoryItems), ct)
            .ConfigureAwait(false);
        await CleanupImagesAsync(removedImagePaths, ct).ConfigureAwait(false);

        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return reloaded;
    }

    public async Task<ClipboardEntry?> UpdateEntryPropertiesAsync(
        long id,
        string? newTextContent,
        string? alias,
        long? groupId,
        bool isPinned,
        bool neverAutoDelete,
        string? hotkeyGesture,
        CancellationToken ct = default)
    {
        var existing = await _repository.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        string? normalizedHotkey = null;
        if (!string.IsNullOrWhiteSpace(hotkeyGesture))
        {
            if (!HotkeyParser.TryParseGesture(hotkeyGesture, out var mods, out var key))
            {
                throw new ArgumentException(Loc.F(LKeys.Core_History_InvalidHotkeyGesture, hotkeyGesture), nameof(hotkeyGesture));
            }

            normalizedHotkey = HotkeyParser.FormatGesture(mods, key);
        }

        var targetId = id;
        if (existing.ContentType == ClipboardContentType.Text &&
            !string.IsNullOrEmpty(newTextContent) &&
            !string.Equals(existing.TextContent, newTextContent, StringComparison.Ordinal))
        {
            var newSize = Encoding.UTF8.GetByteCount(newTextContent);
            if (newSize <= CurrentSettings.MaxClipSizeBytes)
            {
                var payload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = newTextContent };
                var updatedText = await _repository.UpdateTextEntryAsync(
                    id,
                    newTextContent,
                    ContentHashHelper.BuildPreviewText(payload),
                    ContentHashHelper.ComputeTextHash(newTextContent),
                    SemanticClassifier.Classify(ClipboardContentType.Text, newTextContent, CurrentSettings.AutoDetectBareLatex),
                    newSize,
                    _timeProvider.GetUtcNow(),
                    ct).ConfigureAwait(false);
                if (updatedText is not null)
                {
                    targetId = updatedText.Id;
                }
            }
        }

        await _repository.SetAliasAsync(targetId, alias, ct).ConfigureAwait(false);
        await _repository.SetGroupAsync(targetId, groupId, ct).ConfigureAwait(false);
        await _repository.SetPinnedAsync(targetId, isPinned, ct).ConfigureAwait(false);
        await _repository.SetNeverAutoDeleteAsync(targetId, neverAutoDelete, ct).ConfigureAwait(false);
        await _repository.SetHotkeyGestureAsync(targetId, normalizedHotkey, ct).ConfigureAwait(false);
        var result = await _repository.GetByIdAsync(targetId, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task<ClipboardEntry?> UpdateEntryFilePathsAsync(
        long id,
        IReadOnlyList<string> newFilePaths,
        CancellationToken ct = default)
    {
        var cleaned = (newFilePaths ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (cleaned.Length == 0)
        {
            return null;
        }

        var payload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = cleaned
        };
        var hash = ContentHashHelper.ComputeHash(payload);
        var preview = ContentHashHelper.BuildPreviewText(payload);
        var byteSize = Encoding.UTF8.GetByteCount(string.Join('\n', cleaned));
        var updated = await _repository.UpdateFilePathsAsync(id, cleaned, preview, hash, byteSize, ct).ConfigureAwait(false);
        if (updated is not null)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        return updated;
    }

    public async Task<ClipboardEntry?> IngestLanClipAsync(
        ClipboardPayload payload,
        string originDeviceName,
        string originDeviceIp,
        CancellationToken ct = default)
    {
        if (payload.IsEmpty)
        {
            return null;
        }

        string? textContent = payload.TextContent;
        long byteSize;
        switch (payload.ContentType)
        {
            case ClipboardContentType.Text:
                byteSize = Encoding.UTF8.GetByteCount(payload.TextContent ?? string.Empty);
                break;
            case ClipboardContentType.Image:
                byteSize = payload.ImagePngBytes?.Length ?? 0;
                break;
            case ClipboardContentType.Files:
                textContent = string.Join('\n', payload.FilePaths);
                byteSize = Encoding.UTF8.GetByteCount(textContent);
                break;
            default:
                return null;
        }

        if (byteSize == 0 || byteSize > CurrentSettings.MaxClipSizeBytes)
        {
            return null;
        }

        var hash = ContentHashHelper.ComputeHash(payload);
        var now = _timeProvider.GetUtcNow();
        string? imagePath = null;
        if (payload.ContentType == ClipboardContentType.Image && payload.ImagePngBytes is { Length: > 0 })
        {
            imagePath = await _imageStorage.SavePngAsync(hash, payload.ImagePngBytes, ct).ConfigureAwait(false);
        }

        var semanticKind = SemanticClassifier.Classify(payload.ContentType, textContent, CurrentSettings.AutoDetectBareLatex);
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
            SourceApp = string.IsNullOrWhiteSpace(payload.SourceApp) ? originDeviceName : payload.SourceApp,
            GroupId = matchedGroupId,
            IsFromLan = true,
            OriginDeviceName = originDeviceName,
            OriginDeviceIp = originDeviceIp,
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        };

        var saved = await _repository
            .UpsertAsync(entry, promoteOnDuplicate: CurrentSettings.AutoDeduplicateAndPromote, ct)
            .ConfigureAwait(false);
        if (payload.ContentType == ClipboardContentType.Text)
        {
            var validFormats = new List<ClipboardFormatData>(payload.AdditionalFormats.Count);
            if (payload.AdditionalFormats.Count > 0)
            {
                var remainingBudget = Math.Max(0, CurrentSettings.MaxClipSizeBytes - byteSize);
                long formatsBytes = 0;
                foreach (var fmt in payload.AdditionalFormats)
                {
                    if (fmt.Data.Length == 0 || string.IsNullOrWhiteSpace(fmt.FormatName))
                    {
                        continue;
                    }

                    if (formatsBytes + fmt.Data.Length > remainingBudget)
                    {
                        continue;
                    }

                    formatsBytes += fmt.Data.Length;
                    validFormats.Add(fmt);
                }
            }

            if (validFormats.Count > 0)
            {
                await _repository.SaveFormatsAsync(saved.Id, validFormats, ct).ConfigureAwait(false);
                saved = await _repository.GetByIdAsync(saved.Id, ct).ConfigureAwait(false) ?? saved;
            }
            else if (saved.AvailableFormats.Count > 0)
            {
                await _repository.SaveFormatsAsync(saved.Id, Array.Empty<ClipboardFormatData>(), ct).ConfigureAwait(false);
                saved = await _repository.GetByIdAsync(saved.Id, ct).ConfigureAwait(false) ?? saved;
            }
        }

        var removedImagePaths = await _repository
            .PruneOverflowAsync(Math.Max(10, CurrentSettings.MaxHistoryItems), ct)
            .ConfigureAwait(false);
        await CleanupImagesAsync(removedImagePaths, ct).ConfigureAwait(false);

        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return saved with { AllowLanBroadcast = false };
    }

    public async Task TogglePinAsync(long id, bool isPinned, CancellationToken ct = default)
    {
        await _repository.SetPinnedAsync(id, isPinned, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ToggleNeverAutoDeleteAsync(long id, bool neverAutoDelete, CancellationToken ct = default)
    {
        await _repository.SetNeverAutoDeleteAsync(id, neverAutoDelete, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetEntryHotkeyAsync(long id, string? hotkeyGesture, CancellationToken ct = default)
    {
        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(hotkeyGesture))
        {
            if (!HotkeyParser.TryParseGesture(hotkeyGesture, out var mods, out var key))
            {
                throw new ArgumentException(Loc.F(LKeys.Core_History_InvalidHotkeyGesture, hotkeyGesture), nameof(hotkeyGesture));
            }

            normalized = HotkeyParser.FormatGesture(mods, key);
        }

        await _repository.SetHotkeyGestureAsync(id, normalized, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<ClipboardEntry>> GetEntriesWithHotkeysAsync(CancellationToken ct = default)
        => _repository.GetEntriesWithHotkeysAsync(ct);

    public Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default)
        => _repository.GetByIdAsync(id, ct);

    public async Task AssignGroupAsync(long entryId, long? groupId, CancellationToken ct = default)
    {
        await _repository.SetGroupAsync(entryId, groupId, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task BatchAssignGroupAsync(IEnumerable<long> entryIds, long? groupId, CancellationToken ct = default)
    {
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            await _repository.SetGroupAsync(id, groupId, ct).ConfigureAwait(false);
        }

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

    public async Task BatchDeleteAsync(IEnumerable<long> entryIds, CancellationToken ct = default)
    {
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        var removedImages = new List<string>();
        foreach (var id in ids)
        {
            var img = await _repository.DeleteAsync(id, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(img))
            {
                removedImages.Add(img);
            }
        }

        if (removedImages.Count > 0)
        {
            await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);
        }

        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<DeletedEntrySnapshot?> DeleteWithUndoAsync(
        long id,
        TimeSpan? imageGracePeriod = null,
        CancellationToken ct = default)
    {
        var snapshots = await BatchDeleteWithUndoAsync(new[] { id }, imageGracePeriod, ct).ConfigureAwait(false);
        return snapshots.Count > 0 ? snapshots[0] : null;
    }

    public async Task<IReadOnlyList<DeletedEntrySnapshot>> BatchDeleteWithUndoAsync(
        IEnumerable<long> entryIds,
        TimeSpan? imageGracePeriod = null,
        CancellationToken ct = default)
    {
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return Array.Empty<DeletedEntrySnapshot>();
        }

        var grace = imageGracePeriod ?? DefaultUndoImageGracePeriod;
        var snapshots = new List<DeletedEntrySnapshot>(ids.Length);
        var deferredImages = new List<string>();

        foreach (var id in ids)
        {
            var existing = await _repository.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (existing is null)
            {
                continue;
            }

            var formats = await _repository.GetFormatsAsync(id, ct).ConfigureAwait(false);
            var removedImage = await _repository.DeleteAsync(id, ct).ConfigureAwait(false);
            snapshots.Add(new DeletedEntrySnapshot(existing, formats));

            if (!string.IsNullOrWhiteSpace(removedImage))
            {
                deferredImages.Add(removedImage);
            }
        }

        if (deferredImages.Count > 0)
        {
            if (grace <= TimeSpan.Zero)
            {
                await CleanupImagesAsync(deferredImages, ct).ConfigureAwait(false);
            }
            else
            {
                foreach (var img in deferredImages.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    ScheduleDeferredImageCleanup(img, grace);
                }
            }
        }

        if (snapshots.Count > 0)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        return snapshots;
    }

    public async Task<IReadOnlyList<ClipboardEntry>> RestoreDeletedEntriesAsync(
        IEnumerable<DeletedEntrySnapshot> snapshots,
        CancellationToken ct = default)
    {
        var list = snapshots.ToArray();
        if (list.Length == 0)
        {
            return Array.Empty<ClipboardEntry>();
        }

        var restored = new List<ClipboardEntry>(list.Length);
        foreach (var snapshot in list)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.Entry.ImagePath))
            {
                CancelDeferredImageCleanup(snapshot.Entry.ImagePath);
            }

            var entry = await _repository.RestoreAsync(snapshot.Entry, snapshot.Formats, ct).ConfigureAwait(false);
            restored.Add(entry);
        }

        HistoryChanged?.Invoke(this, EventArgs.Empty);
        _logger.EntriesRestoredViaUndo(restored.Count);
        return restored;
    }

    public Task<int> GetUnprotectedCountAsync(CancellationToken ct = default)
        => _repository.GetUnprotectedCountAsync(ct);

    public async Task<int> ClearUnpinnedAsync(CancellationToken ct = default)
    {
        var (deletedCount, removedImages) = await _repository.ClearUnpinnedAsync(ct).ConfigureAwait(false);
        await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return deletedCount;
    }

    public async Task<int> PruneExpiredAsync(CancellationToken ct = default)
    {
        if (CurrentSettings.AutoExpireDays <= 0)
        {
            return 0;
        }

        var cutoff = _timeProvider.GetUtcNow().AddDays(-CurrentSettings.AutoExpireDays);
        var (deletedCount, removedImages) = await _repository.PruneExpiredAsync(cutoff, ct).ConfigureAwait(false);
        if (removedImages.Count > 0)
        {
            await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);
        }

        if (deletedCount > 0)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        return deletedCount;
    }

    public async Task<OrphanImageCleanupResult> CleanupOrphanImagesAsync(CancellationToken ct = default)
    {
        var referenced = await _repository.GetReferencedImagePathsAsync(ct).ConfigureAwait(false);
        var protectedNames = new HashSet<string>(referenced, StringComparer.OrdinalIgnoreCase);

        lock (_deferredImageLock)
        {
            foreach (var pendingName in _deferredImageDeletes.Keys)
            {
                protectedNames.Add(pendingName);
            }
        }

        var result = await _imageStorage.CleanupOrphanImagesAsync(protectedNames, ct).ConfigureAwait(false);
        if (result.DeletedFileCount > 0)
        {
            _logger.HistoryOrphanImagesCleaned(result.DeletedFileCount, result.ReclaimedBytes);
        }
        else
        {
            _logger.HistoryOrphanImagesNoneFound();
        }

        return result;
    }

    public async Task<DatabaseMaintenanceResult> CompactDatabaseAsync(CancellationToken ct = default)
    {
        var vacuum = await _repository.VacuumAsync(ct).ConfigureAwait(false);
        var orphan = await CleanupOrphanImagesAsync(ct).ConfigureAwait(false);
        return new DatabaseMaintenanceResult(
            vacuum.SizeBeforeBytes,
            vacuum.SizeAfterBytes,
            orphan.DeletedFileCount,
            orphan.ReclaimedBytes);
    }

    public Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct = default)
        => _repository.GetDatabaseSizeBytesAsync(ct);

    public Task<IReadOnlyList<CopyBufferItem>> GetCopyBuffersAsync(CancellationToken ct = default)
        => _repository.GetCopyBuffersAsync(ct);

    public async Task<CopyBufferItem?> StoreCurrentClipboardToBufferAsync(int slot, CancellationToken ct = default)
    {
        ValidateCopyBufferSlot(slot);
        var payload = await _clipboardGateway.ReadAsync(ct).ConfigureAwait(false);
        if (payload is null || payload.IsEmpty)
        {
            return null;
        }

        var text = payload.ContentType == ClipboardContentType.Files
            ? string.Join('\n', payload.FilePaths)
            : (payload.TextContent ?? ContentHashHelper.BuildPreviewText(payload));
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var preview = ContentHashHelper.BuildPreviewText(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text
        });

        var saved = await _repository.SaveCopyBufferAsync(slot, text, preview, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task<CopyBufferItem?> StoreEntryToBufferAsync(int slot, ClipboardEntry entry, CancellationToken ct = default)
    {
        ValidateCopyBufferSlot(slot);
        var text = entry.ContentType == ClipboardContentType.Text
            ? (entry.TextContent ?? entry.PreviewText)
            : (entry.ContentType == ClipboardContentType.Files && entry.FilePaths.Count > 0
                ? string.Join('\n', entry.FilePaths)
                : entry.PreviewText);

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var preview = ContentHashHelper.BuildPreviewText(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text
        });

        var saved = await _repository.SaveCopyBufferAsync(slot, text, preview, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task<bool> PasteFromCopyBufferAsync(int slot, CancellationToken ct = default)
    {
        ValidateCopyBufferSlot(slot);
        var buffers = await _repository.GetCopyBuffersAsync(ct).ConfigureAwait(false);
        var item = buffers.FirstOrDefault(b => b.Slot == slot);
        if (item is null || item.IsEmpty)
        {
            return false;
        }

        return await CopyTransientTextAsync(item.TextContent!, ct).ConfigureAwait(false);
    }

    public async Task ClearCopyBufferAsync(int slot, CancellationToken ct = default)
    {
        ValidateCopyBufferSlot(slot);
        await _repository.ClearCopyBufferAsync(slot, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ValidateCopyBufferSlot(int slot)
    {
        if (slot is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(slot), "Copy buffer slot must be between 1 and 3.");
        }
    }

    public async Task UpdateSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        var normalized = AppSettingsSanitizer.Sanitize(settings);

        if (normalized.CaptureEnabled != CurrentSettings.CaptureEnabled)
        {
            lock (_pauseLock)
            {
                _pausedUntilUtc = null;
                _pauseResumeTimer?.Dispose();
                _pauseResumeTimer = null;
            }
        }

        await _settingsRepository.SaveAsync(normalized, ct).ConfigureAwait(false);
        CurrentSettings = normalized;

        var removedImages = await _repository.PruneOverflowAsync(normalized.MaxHistoryItems, ct).ConfigureAwait(false);
        await CleanupImagesAsync(removedImages, ct).ConfigureAwait(false);

        if (normalized.AutoExpireDays > 0)
        {
            await PruneExpiredAsync(ct).ConfigureAwait(false);
        }

        EnsurePeriodicExpirationTimer(normalized.AutoExpireDays);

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

    public async Task RenameGroupAsync(long groupId, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException(Loc.T(LKeys.Core_History_GroupNameEmpty), nameof(newName));
        }

        await _repository.RenameGroupAsync(groupId, newName.Trim(), ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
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

    public async Task UpdateAutoRuleAsync(AutoRule rule, CancellationToken ct = default)
    {
        await _repository.UpdateAutoRuleAsync(rule, ct).ConfigureAwait(false);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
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

    private void OnTemporaryPauseExpired(object? state)
    {
        var transitioned = false;
        lock (_pauseLock)
        {
            if (_disposed || !_pausedUntilUtc.HasValue)
            {
                return;
            }

            if ((state is DateTimeOffset expected && _pausedUntilUtc.Value == expected) ||
                _timeProvider.GetUtcNow() >= _pausedUntilUtc.Value)
            {
                _pausedUntilUtc = null;
                _pauseResumeTimer?.Dispose();
                _pauseResumeTimer = null;
                transitioned = true;
            }
        }

        if (transitioned)
        {
            _logger.CapturePauseCleared("timer_expired");
            SettingsChanged?.Invoke(this, CurrentSettings);
        }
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
        {
            if (string.IsNullOrWhiteSpace(ignored)) return false;
            var cleanIgnored = ignored.Trim();
            if (cleanIgnored.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                cleanIgnored = cleanIgnored[..^4];
            }

            return string.Equals(cleanIgnored, clean, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ignored.Trim(), processName.Trim(), StringComparison.OrdinalIgnoreCase);
        });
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

    private void ScheduleDeferredImageCleanup(string imagePath, TimeSpan gracePeriod)
    {
        var fileName = Path.GetFileName(imagePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        lock (_deferredImageLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_deferredImageDeletes.TryGetValue(fileName, out var existing))
            {
                existing.Timer.Dispose();
            }

            var token = Guid.NewGuid();
            var timer = _timeProvider.CreateTimer(
                OnDeferredImageTimerElapsed,
                (FileName: fileName, ImagePath: imagePath, Token: token),
                gracePeriod,
                Timeout.InfiniteTimeSpan);
            _deferredImageDeletes[fileName] = (token, timer);
        }
    }

    private void CancelDeferredImageCleanup(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return;
        }

        var fileName = Path.GetFileName(imagePath);
        lock (_deferredImageLock)
        {
            if (_deferredImageDeletes.Remove(fileName, out var existing))
            {
                existing.Timer.Dispose();
            }
        }
    }

    private void OnDeferredImageTimerElapsed(object? state)
    {
        if (state is not ValueTuple<string, string, Guid> payload)
        {
            return;
        }

        var (fileName, imagePath, token) = payload;
        var shouldCleanup = false;
        lock (_deferredImageLock)
        {
            if (!_disposed &&
                _deferredImageDeletes.TryGetValue(fileName, out var current) &&
                current.Token == token)
            {
                _deferredImageDeletes.Remove(fileName);
                current.Timer.Dispose();
                shouldCleanup = true;
            }
        }

        if (shouldCleanup)
        {
            _ = CleanupDeferredImageSafeAsync(imagePath);
        }
    }

    private async Task CleanupDeferredImageSafeAsync(string imagePath)
    {
        try
        {
            await CleanupImagesAsync(new[] { imagePath }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.DeferredImageCleanupFailed(ex, LogCorrelation.FileNameOnly(imagePath));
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

    private void EnsurePeriodicExpirationTimer(int autoExpireDays)
    {
        lock (_pauseLock)
        {
            if (_disposed)
            {
                return;
            }

            _autoExpireTimer?.Dispose();
            _autoExpireTimer = null;

            if (autoExpireDays > 0)
            {
                var period = TimeSpan.FromHours(6);
                _autoExpireTimer = _timeProvider.CreateTimer(
                    _ => _ = RunPeriodicExpirationSafeAsync(),
                    null,
                    period,
                    period);
            }
        }
    }

    private async Task RunPeriodicExpirationSafeAsync()
    {
        if (_disposed || CurrentSettings.AutoExpireDays <= 0)
        {
            return;
        }

        try
        {
            var expired = await PruneExpiredAsync(CancellationToken.None).ConfigureAwait(false);
            if (expired > 0)
            {
                _logger.EntriesAutoExpired(expired, CurrentSettings.AutoExpireDays, "periodic");
            }
        }
        catch (Exception ex)
        {
            _logger.PeriodicAutoExpireFailed(ex, ex.Message);
        }
    }

    public void Dispose()
    {
        lock (_pauseLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pauseResumeTimer?.Dispose();
            _pauseResumeTimer = null;
            _autoExpireTimer?.Dispose();
            _autoExpireTimer = null;
        }

        lock (_deferredImageLock)
        {
            foreach (var entry in _deferredImageDeletes.Values)
            {
                entry.Timer.Dispose();
            }

            _deferredImageDeletes.Clear();
        }

        _captureGate.Dispose();
    }
}
