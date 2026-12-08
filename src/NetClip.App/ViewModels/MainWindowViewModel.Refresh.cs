using System.Collections.ObjectModel;
using NetClip.App.Converters;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

/// <summary>
/// High-performance refresh orchestration for <see cref="MainWindowViewModel"/>:
/// staleness-checked QuickPaste fast path, metadata caching during pure search/filter queries,
/// coalesced background history mutation refreshes, and in-place <see cref="Entries"/>
/// synchronization to avoid tearing down realized virtualized list containers.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// When true (Fluent v2 desktop windows), RefreshAsync skips the 5 legacy single-window
    /// SQLite queries (RecentTop4, AutoRules, CopyBuffers, TopSourceApps, DbSize).
    /// </summary>
    public bool IsFluentWindowMode { get; set; }

    private sealed record RefreshStateSignature(
        long HistoryVersion,
        string SearchText,
        SearchMatchMode MatchMode,
        bool CaseSensitive,
        string ActiveNavKey,
        string QuickChipFilter,
        bool IsQuickPinnedToggle,
        long? SelectedQuickGroupId,
        int SortOrderIndex,
        bool IsDetailEditMode,
        string SourceAppFilter,
        int TimeRangeIndex,
        bool RichFormatOnly,
        bool HasHotkeyOnly,
        string QuickRange,
        bool SingleDigit,
        int SummaryMaxLines);

    private RefreshStateSignature? _lastRefreshSignature;
    private DateTimeOffset _lastRefreshUtc;
    private long _lastMetadataHistoryVersion = -1;
    private ClipboardStats? _cachedStats;
    private IReadOnlyList<ClipGroup>? _cachedGroups;
    private int _historyRefreshState; // 0 = idle, 1 = running, 2 = running + pending
    private ClipboardEntryViewModel? _inspectorHexSourceEntry;
    private ClipboardEntryViewModel? _lastSelectedListEntry;

    partial void OnInspectorTabChanging(string value)
    {
        if (string.Equals(value, "hex", StringComparison.Ordinal) &&
            SelectedEntry is { IsText: true } entry &&
            !ReferenceEquals(_inspectorHexSourceEntry, entry))
        {
            _inspectorHexSourceEntry = entry;
            InspectorHexText = NetClip.App.Services.ImageInspectionHelper.BuildHexDump(entry.FullText);
        }
    }

    private void SyncSelectedListEntryState(ClipboardEntryViewModel? entry)
    {
        if (!ReferenceEquals(_lastSelectedListEntry, entry))
        {
            if (_lastSelectedListEntry is not null)
            {
                _lastSelectedListEntry.IsSelectedInList = false;
            }

            _lastSelectedListEntry = entry;
            if (entry is not null)
            {
                entry.IsSelectedInList = true;
            }
        }
        else if (entry is not null && !entry.IsSelectedInList)
        {
            entry.IsSelectedInList = true;
        }
    }

    private void SyncInspectorHexForEntry(ClipboardEntryViewModel entry)
    {
        if (IsInspectorTabHex)
        {
            _inspectorHexSourceEntry = entry;
            InspectorHexText = NetClip.App.Services.ImageInspectionHelper.BuildHexDump(entry.FullText);
        }
        else
        {
            _inspectorHexSourceEntry = null;
            InspectorHexText = string.Empty;
        }
    }

    private RefreshStateSignature CaptureRefreshSignature() => new(
        _historyService.HistoryVersion,
        SearchText,
        SearchMatchMode,
        IsCaseSensitiveSearch,
        ActiveNavKey,
        QuickChipFilter,
        IsQuickPinnedToggle,
        SelectedQuickGroupId,
        SelectedSortOrderIndex,
        ScreenMode == AppScreenMode.DetailEdit,
        ScreenMode == AppScreenMode.Workbench ? SelectedSourceAppFilter : AllSourceAppsOption,
        ScreenMode == AppScreenMode.Workbench ? SelectedTimeRangeIndex : 0,
        ScreenMode == AppScreenMode.Workbench && FilterRichFormatOnly,
        ScreenMode == AppScreenMode.Workbench && FilterHasHotkeyOnly,
        CurrentSettingsSnapshot.InWindowQuickPasteRange,
        CurrentSettingsSnapshot.SingleDigitQuickPaste,
        EffectiveQuickPasteSummaryMaxLines);

    /// <summary>
    /// Fast-path refresh used when re-opening QuickPaste: skips SQLite roundtrips and
    /// <see cref="Entries"/> container churn when neither history data nor active query/settings changed
    /// within the last 30 seconds.
    /// </summary>
    public Task RefreshIfStaleAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        var currentSig = CaptureRefreshSignature();
        var now = _timeProvider.GetUtcNow();
        if (_lastRefreshSignature is not null &&
            _lastRefreshSignature == currentSig &&
            Entries.Count > 0 &&
            (now - _lastRefreshUtc) < TimeSpan.FromSeconds(30))
        {
            if (SelectedEntry is null)
            {
                _uiPost(() =>
                {
                    if (!_disposed && SelectedEntry is null && Entries.Count > 0)
                    {
                        SelectedEntry = Entries[0];
                    }
                });
            }

            return Task.CompletedTask;
        }

        return RefreshAsync(ct);
    }

    public Task RefreshAsync(CancellationToken ct = default, long? preferredSelectedId = null)
        => RefreshCoreAsync(ct, preferredSelectedId, allowMetadataCache: false);

    private async Task RefreshCoreAsync(CancellationToken ct, long? preferredSelectedId, bool allowMetadataCache)
    {
        var startSignature = CaptureRefreshSignature();
        var query = BuildActiveQuery(offset: 0, limit: _pageSize + 1);
        var rawItems = await _historyService.QueryAsync(query, ct).ConfigureAwait(false);
        var hasMore = rawItems.Count > _pageSize;
        var items = hasMore ? rawItems.Take(_pageSize).ToArray() : rawItems;

        ClipboardStats stats;
        IReadOnlyList<ClipGroup> groups;
        var currentHistoryVersion = _historyService.HistoryVersion;
        if (allowMetadataCache &&
            _cachedStats is not null &&
            _cachedGroups is not null &&
            _lastMetadataHistoryVersion == currentHistoryVersion)
        {
            stats = _cachedStats;
            groups = _cachedGroups;
        }
        else
        {
            stats = await _historyService.GetStatsAsync(ct).ConfigureAwait(false);
            groups = await _historyService.GetGroupsAsync(ct).ConfigureAwait(false);
            _cachedStats = stats;
            _cachedGroups = groups;
            _lastMetadataHistoryVersion = currentHistoryVersion;
        }

        IReadOnlyList<ClipboardEntry> top4 = Array.Empty<ClipboardEntry>();
        IReadOnlyList<CopyBufferItem> buffers = Array.Empty<CopyBufferItem>();
        IReadOnlyList<string> topSourceApps = Array.Empty<string>();
        long dbSize = 0;

        if (!IsFluentWindowMode)
        {
            top4 = await _historyService.QueryAsync(new ClipboardQuery { Limit = 4 }, ct).ConfigureAwait(false);
            buffers = await _historyService.GetCopyBuffersAsync(ct).ConfigureAwait(false);
            topSourceApps = await _historyService.GetTopSourceAppsAsync(15, ct).ConfigureAwait(false);
            dbSize = await _historyService.GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        _uiPost(() =>
        {
            if (_disposed) return;

            var now = _timeProvider.GetUtcNow();
            var keepId = preferredSelectedId ?? (ScreenMode == AppScreenMode.DetailEdit ? SelectedEntry?.Id : null);

            var quickRange = CurrentSettingsSnapshot.InWindowQuickPasteRange;
            var singleDigit = CurrentSettingsSnapshot.SingleDigitQuickPaste;
            var summaryMaxLines = EffectiveQuickPasteSummaryMaxLines;
            var canReuseRelativeTime = _lastRefreshSignature is not null && (now - _lastRefreshUtc) < TimeSpan.FromSeconds(30);

            // In-place synchronization: reuse unchanged ClipboardEntryViewModels and replace changed slots
            // via Entries[i] = nextVm instead of Clear()+N*Add(), so Avalonia's VirtualizingStackPanel
            // reuses existing realized ListBoxItem containers (and their inline buttons/checkboxes).
            var toDispose = new List<ClipboardEntryViewModel>();
            for (var i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                var quickIndex = i + 1;
                if (i < Entries.Count &&
                    CanReuseEntryViewModel(Entries[i], entry, quickIndex, quickRange, singleDigit, summaryMaxLines, canReuseRelativeTime))
                {
                    continue;
                }

                var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                var nextVm = new ClipboardEntryViewModel(entry, imgPath, quickIndex, now, quickRange, singleDigit, summaryMaxLines);
                if (i < Entries.Count)
                {
                    toDispose.Add(Entries[i]);
                    Entries[i] = nextVm;
                }
                else
                {
                    Entries.Add(nextVm);
                }
            }

            while (Entries.Count > items.Count)
            {
                var lastIdx = Entries.Count - 1;
                toDispose.Add(Entries[lastIdx]);
                Entries.RemoveAt(lastIdx);
            }

            HasMoreEntries = hasMore;
            IsLoadingMore = false;

            if (!IsFluentWindowMode || RecentTop4Entries.Count > 0)
            {
                foreach (var old in RecentTop4Entries) old.Dispose();
                RecentTop4Entries.Clear();
                for (var i = 0; i < top4.Count; i++)
                {
                    var entry = top4[i];
                    var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                        ? _imageStorage.GetFullPath(entry.ImagePath)
                        : null;
                    RecentTop4Entries.Add(new ClipboardEntryViewModel(entry, imgPath, i + 1, now, quickRange, singleDigit, summaryMaxLines));
                }
            }

            if (!AreGroupsEquivalent(Groups, groups, ActiveNavKey))
            {
                Groups.Clear();
                foreach (var g in groups)
                {
                    var selected = ActiveNavKey == $"group:{g.Id}";
                    Groups.Add(new ClipGroupViewModel(g, selected));
                }
            }

            if (!IsFluentWindowMode || CopyBuffers.Count > 0)
            {
                CopyBuffers.Clear();
                foreach (var b in buffers)
                {
                    CopyBuffers.Add(new CopyBufferViewModel(b));
                }
            }

            // Refresh top source app filter choices while preserving current selection
            if (!IsFluentWindowMode)
            {
                _isUpdatingFilterOptions = true;
                try
                {
                    var prevSourceApp = SelectedSourceAppFilter;
                    var desiredApps = new List<string>(topSourceApps.Count + 2) { AllSourceAppsOption };
                    var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AllSourceAppsOption };
                    foreach (var app in topSourceApps)
                    {
                        if (seenApps.Add(app))
                        {
                            desiredApps.Add(app);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(prevSourceApp) &&
                        !string.Equals(prevSourceApp, AllSourceAppsOption, StringComparison.Ordinal) &&
                        seenApps.Add(prevSourceApp))
                    {
                        desiredApps.Add(prevSourceApp);
                    }

                    if (!SourceAppFilterOptions.SequenceEqual(desiredApps, StringComparer.Ordinal))
                    {
                        SourceAppFilterOptions.Clear();
                        foreach (var app in desiredApps)
                        {
                            SourceAppFilterOptions.Add(app);
                        }
                    }

                    SelectedSourceAppFilter = desiredApps.FirstOrDefault(a =>
                        string.Equals(a, prevSourceApp, StringComparison.OrdinalIgnoreCase)) ?? AllSourceAppsOption;
                }
                finally
                {
                    _isUpdatingFilterOptions = false;
                }
            }

            if (SelectedBatchGroup is null || Groups.All(g => g.Id != SelectedBatchGroup.Id))
            {
                SelectedBatchGroup = Groups.FirstOrDefault();
            }

            if (!IsFluentWindowMode)
            {
                DatabaseSizeLabel = ClipboardConverters.FormatByteSize(dbSize);
            }

            if (SelectedEntries.Count > 0)
            {
                SelectedEntries.Clear();
                OnPropertyChanged(nameof(SelectedCount));
                OnPropertyChanged(nameof(HasMultipleSelected));
                OnPropertyChanged(nameof(MultiSelectionSummary));
            }

            AllCount = stats.TotalCount;
            PinnedCount = stats.PinnedCount;
            CodeJsonCount = stats.CodeJsonCount;
            CliCount = stats.CliCount;
            ImageCount = stats.ImageCount;
            TextLinkCount = stats.TextLinkCount;
            LinkCount = stats.LinkCount;
            LatexCount = stats.LatexCount;

            var nextSelected = keepId.HasValue
                ? Entries.FirstOrDefault(e => e.Id == keepId.Value) ?? Entries.FirstOrDefault()
                : Entries.FirstOrDefault();
            SelectedEntry = nextSelected;

            // Dispose replaced/removed VMs only after SelectedEntry has moved off them
            foreach (var old in toDispose)
            {
                if (!ReferenceEquals(old, SelectedEntry))
                {
                    old.Dispose();
                }
            }

            IsTemporarilyPaused = _historyService.CapturePausedUntilUtc.HasValue;
            _lastRefreshSignature = startSignature with
            {
                QuickRange = quickRange,
                SingleDigit = singleDigit,
                SummaryMaxLines = summaryMaxLines
            };
            _lastRefreshUtc = now;

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(VisibleCountSummary));
            OnPropertyChanged(nameof(LoadMoreButtonText));
            OnPropertyChanged(nameof(RecordCapacitySummary));
            OnPropertyChanged(nameof(TotalRecordsBadge));
            OnPropertyChanged(nameof(GroupsHeaderTitle));
            OnPropertyChanged(nameof(TrayStatusSubtitle));
            NotifyFluentAfterRefresh(stats);
        });
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        // Coalesce bursty clipboard/sync mutations so at most one background refresh runs at a time,
        // followed by a single trailing refresh if further mutations arrived in-flight.
        var previous = Interlocked.Exchange(ref _historyRefreshState, 2);
        if (previous != 0)
        {
            return;
        }

        _ = DrainCoalescedHistoryRefreshesAsync();
    }

    private async Task DrainCoalescedHistoryRefreshesAsync()
    {
        try
        {
            while (!_disposed)
            {
                Interlocked.Exchange(ref _historyRefreshState, 1);
                await RefreshCoreAsync(CancellationToken.None, preferredSelectedId: null, allowMetadataCache: false).ConfigureAwait(false);

                if (Interlocked.CompareExchange(ref _historyRefreshState, 0, 1) == 1)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Interlocked.Exchange(ref _historyRefreshState, 0);
        }
        catch
        {
            Interlocked.Exchange(ref _historyRefreshState, 0);
        }
    }

    private static bool CanReuseEntryViewModel(
        ClipboardEntryViewModel existing,
        ClipboardEntry incoming,
        int quickIndex,
        string quickRange,
        bool singleDigit,
        int summaryMaxLines,
        bool canReuseRelativeTime)
    {
        if (!canReuseRelativeTime || existing.QuickIndex != quickIndex)
        {
            return false;
        }

        var prev = existing.Model;
        if (prev.Id != incoming.Id ||
            prev.LastUsedAtUtc != incoming.LastUsedAtUtc ||
            prev.IsPinned != incoming.IsPinned ||
            prev.NeverAutoDelete != incoming.NeverAutoDelete ||
            prev.PasteCount != incoming.PasteCount ||
            prev.GroupId != incoming.GroupId ||
            prev.ContentType != incoming.ContentType ||
            prev.SemanticKind != incoming.SemanticKind ||
            !string.Equals(prev.ContentHash, incoming.ContentHash, StringComparison.Ordinal) ||
            !string.Equals(prev.PreviewText, incoming.PreviewText, StringComparison.Ordinal) ||
            !string.Equals(prev.Alias, incoming.Alias, StringComparison.Ordinal) ||
            !string.Equals(prev.HotkeyGesture, incoming.HotkeyGesture, StringComparison.Ordinal) ||
            !string.Equals(prev.GroupName, incoming.GroupName, StringComparison.Ordinal) ||
            !string.Equals(prev.ImagePath, incoming.ImagePath, StringComparison.Ordinal))
        {
            return false;
        }

        existing.UpdateQuickIndexFormat(quickRange, singleDigit);
        existing.UpdateQuickPasteSummaryLines(summaryMaxLines);
        return true;
    }

    private static bool AreGroupsEquivalent(
        ObservableCollection<ClipGroupViewModel> existing,
        IReadOnlyList<ClipGroup> incoming,
        string activeNavKey)
    {
        if (existing.Count != incoming.Count)
        {
            return false;
        }

        for (var i = 0; i < incoming.Count; i++)
        {
            var cur = existing[i];
            var next = incoming[i];
            var shouldSelect = activeNavKey == $"group:{next.Id}";
            if (cur.Id != next.Id ||
                cur.EntryCount != next.EntryCount ||
                cur.IsSelected != shouldSelect ||
                cur.HasEnabledAutoRule != next.HasEnabledAutoRule ||
                !string.Equals(cur.Name, next.Name, StringComparison.Ordinal) ||
                !string.Equals(cur.Model.Description, next.Description, StringComparison.Ordinal) ||
                !string.Equals(cur.RuleSummaryLabel, next.RuleSummaryLabel, StringComparison.Ordinal) ||
                !string.Equals(cur.IconKey, next.IconKey, StringComparison.Ordinal) ||
                !string.Equals(cur.AccentKind, next.AccentKind, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
