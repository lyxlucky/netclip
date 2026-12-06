using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using Xunit;

namespace NetClip.Tests;

public sealed class SettingsGeneralTabTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
    private readonly TestGateway _gateway = new();
    private readonly TestForegroundService _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;
    private readonly ResolvedStoragePaths _storagePaths;

    public SettingsGeneralTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipSettingsGeneralTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "settings_general.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            _foreground,
            timeProvider: _clock);
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
        _storagePaths = new ResolvedStoragePaths(
            false,
            _tempDir,
            dbPath,
            Path.Combine(_tempDir, "images"),
            Path.Combine(_tempDir, "logs"),
            null);
    }

    public async Task InitializeAsync() => await _historyService.InitializeAsync();

    public Task DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ImportConfigJson_RejectsClipboardBackupManifest_AndPreservesDraft()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        vm.ListFontSize = 16;
        vm.AutoDeduplicateAndPromote = false;

        // Export a clipboard history backup JSON (NOT a settings config JSON)
        await _historyService.CreateManualTextClipAsync("backup-entry-1");
        var backupPath = Path.Combine(_tempDir, "clipboard_backup.json");
        await _dataTransfer.ExportJsonAsync(backupPath);

        await vm.ImportConfigJsonAsync(backupPath);

        // Must reject with explicit error and preserve current draft untouched
        Assert.Contains("剪贴板历史备份", vm.StatusBannerText);
        Assert.Equal(16, vm.ListFontSize);
        Assert.False(vm.AutoDeduplicateAndPromote);

        // Empty JSON object must also be rejected without resetting draft to defaults
        var emptyObjPath = Path.Combine(_tempDir, "empty_obj.json");
        await File.WriteAllTextAsync(emptyObjPath, "{}");
        await vm.ImportConfigJsonAsync(emptyObjPath);
        Assert.Contains("导入配置失败", vm.StatusBannerText);
        Assert.Equal(16, vm.ListFontSize);
        Assert.False(vm.AutoDeduplicateAndPromote);
    }

    [Fact]
    public async Task ImportConfigJson_PreservesUnmappedFields_OnSubsequentSave()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        var importedSettings = new AppSettings
        {
            CaptureEnabled = false,
            EnableCopyBufferHotkeys = true,
            InWindowQuickPasteRange = "Alt + 1 .. 9",
            ListFontSize = 15,
            CustomPasteRules =
            [
                new AppPasteRule("alacritty", PasteShortcutStyle.CtrlShiftV),
                new AppPasteRule("wezterm-gui", PasteShortcutStyle.ShiftInsert)
            ]
        };

        var configPath = Path.Combine(_tempDir, "imported_config.json");
        await _dataTransfer.ExportSettingsJsonAsync(importedSettings, configPath);

        await vm.ImportConfigJsonAsync(configPath);
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        var persisted = await _settingsRepo.LoadAsync();
        Assert.False(persisted.CaptureEnabled);
        Assert.True(persisted.EnableCopyBufferHotkeys);
        Assert.Equal("Alt + 1 .. 9", persisted.InWindowQuickPasteRange);
        Assert.Equal(15, persisted.ListFontSize);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, persisted.ResolvePasteShortcut("alacritty"));
        Assert.Equal(PasteShortcutStyle.ShiftInsert, persisted.ResolvePasteShortcut("wezterm-gui"));
    }

    [Fact]
    public async Task ExportConfigJson_UsesV2SchemaEnvelope_AndStripsMachineSpecificFields()
    {
        var exportPath = Path.Combine(_tempDir, "v2_config.json");
        var source = new AppSettings
        {
            LanSyncSharedKey = "super-secret-lan-key-1234567890",
            LanDeviceId = "device-uuid-machine-A",
            LanPreferredBindHost = "192.168.100.55",
            SavedQuickPasteX = 1200,
            SavedQuickPasteY = 400,
            SavedWorkbenchWidth = 1440,
            ListFontSize = 14
        };

        await _dataTransfer.ExportSettingsJsonAsync(source, exportPath);
        var rawJson = await File.ReadAllTextAsync(exportPath);

        using var doc = JsonDocument.Parse(rawJson);
        Assert.Equal("netclip-config", doc.RootElement.GetProperty("$schema").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("autoRules", out var rulesProp));
        Assert.Equal(3, rulesProp.GetArrayLength());

        Assert.DoesNotContain("super-secret-lan-key-1234567890", rawJson);
        Assert.DoesNotContain("device-uuid-machine-A", rawJson);
        Assert.DoesNotContain("192.168.100.55", rawJson);

        var loaded = await _dataTransfer.ImportSettingsJsonAsync(exportPath);
        Assert.NotNull(loaded);
        Assert.Equal(string.Empty, loaded!.LanSyncSharedKey);
        Assert.Equal(string.Empty, loaded.LanDeviceId);
        Assert.Equal(string.Empty, loaded.LanPreferredBindHost);
        Assert.Null(loaded.SavedQuickPasteX);
        Assert.Null(loaded.SavedWorkbenchWidth);
        Assert.Equal(14, loaded.ListFontSize);
    }

    [Fact]
    public async Task AutoDeduplicateOff_CreatesNewEntryInsteadOfHidingDuplicate()
    {
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { AutoDeduplicateAndPromote = false });

        _foreground.CurrentApp = "Notepad";
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Repeated Clip" };
        var first = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(first);

        // Rapid duplicate OS notification within 2 seconds from the same app is debounced
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        var debounced = await _historyService.CaptureCurrentClipboardAsync();
        Assert.Null(debounced);

        // Copying a different item then copying the same item again creates a visible new entry at the top
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Middle Clip" };
        var middle = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(middle);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Repeated Clip" };
        var secondCopy = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(secondCopy);
        Assert.NotEqual(first!.Id, secondCopy!.Id);

        var all = await _historyService.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Equal(3, all.Count);
        Assert.Equal(secondCopy.Id, all[0].Id);
        Assert.Equal(middle!.Id, all[1].Id);
        Assert.Equal(first.Id, all[2].Id);
    }

    [Fact]
    public async Task AutoDeduplicateOn_ClearsLanMetadataOnLocalRecopy_AndClearsStaleRichFormats()
    {
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { AutoDeduplicateAndPromote = true });

        var htmlBytes = Encoding.UTF8.GetBytes("<b>Shared Hello</b>");
        var lanEntry = await _historyService.IngestLanClipAsync(
            new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = "Shared Hello",
                AdditionalFormats = [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]
            },
            originDeviceName: "REMOTE-MAC",
            originDeviceIp: "10.0.0.42");
        Assert.NotNull(lanEntry);
        Assert.True(lanEntry!.IsFromLan);
        Assert.Equal("REMOTE-MAC", lanEntry.OriginDeviceName);
        Assert.Contains(ClipboardFormatNames.Html, lanEntry.AvailableFormats);

        // Local plain-text re-copy of the same text should promote in place, reset LAN origin, and clear stale HTML format
        _clock.Advance(TimeSpan.FromSeconds(10));
        _foreground.CurrentApp = "Code";
        _gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Shared Hello"
        };
        var localRecopy = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(localRecopy);
        Assert.Equal(lanEntry.Id, localRecopy!.Id);
        Assert.False(localRecopy.IsFromLan);
        Assert.Null(localRecopy.OriginDeviceName);
        Assert.Null(localRecopy.OriginDeviceIp);
        Assert.Equal("Code", localRecopy.SourceApp);
        Assert.Empty(localRecopy.AvailableFormats);
        Assert.Equal(_clock.GetUtcNow(), localRecopy.CreatedAtUtc);
        Assert.Equal(_clock.GetUtcNow(), localRecopy.LastUsedAtUtc);
    }

    [Fact]
    public async Task AutoRules_CreateToggleDelete_PersistsAndRoutesNewClip()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // 3 seeded default rules should be visible
        Assert.Equal(3, vm.AutoRules.Count);
        Assert.Equal(3, vm.AvailableGroups.Count);

        // Invalid regex pattern should block save with explicit validation error
        vm.BeginCreateAutoRuleCommand.Execute(null);
        vm.NewAutoRuleName = "Bad Regex Rule";
        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        vm.NewAutoRulePattern = "[unclosed-group";
        Assert.True(vm.HasAutoRulePatternError);
        await vm.SaveAutoRuleCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.AutoRules.Count);

        // Valid rule should persist and immediately classify a newly captured clip
        var targetGroup = vm.AvailableGroups.First(g => g.Name == "常用部署命令");
        vm.NewAutoRuleName = "Deploy Tag Rule";
        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        vm.NewAutoRulePattern = @"^DEPLOY_TAG_\d+$";
        vm.SelectedAutoRuleTargetGroup = targetGroup;
        Assert.False(vm.HasAutoRulePatternError);

        await vm.SaveAutoRuleCommand.ExecuteAsync(null);
        Assert.Equal(4, vm.AutoRules.Count);
        var createdVm = Assert.Single(vm.AutoRules, r => r.Name == "Deploy Tag Rule");
        Assert.True(createdVm.IsEnabled);

        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "DEPLOY_TAG_42" };
        var matchedEntry = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(matchedEntry);
        Assert.Equal(targetGroup.Id, matchedEntry!.GroupId);

        // Toggle rule off -> subsequent matching clip should NOT be routed to that group
        await vm.ToggleAutoRuleCommand.ExecuteAsync(createdVm);
        var toggledVm = Assert.Single(vm.AutoRules, r => r.Id == createdVm.Id);
        Assert.False(toggledVm.IsEnabled);

        _clock.Advance(TimeSpan.FromSeconds(5));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "DEPLOY_TAG_99" };
        var unmatchedEntry = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(unmatchedEntry);
        Assert.Null(unmatchedEntry!.GroupId);

        // Delete rule -> removed from persistence
        await vm.DeleteAutoRuleCommand.ExecuteAsync(toggledVm);
        Assert.Equal(3, vm.AutoRules.Count);
        Assert.DoesNotContain(vm.AutoRules, r => r.Id == createdVm.Id);
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class TestGateway : IClipboardGateway
    {
        public ClipboardPayload? NextPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class TestForegroundService : IForegroundWindowService
    {
        public string? CurrentApp { get; set; } = "TestApp";
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => CurrentApp;
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }
}
