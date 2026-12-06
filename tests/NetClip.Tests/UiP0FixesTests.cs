using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class UiP0FixesTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public UiP0FixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipUiP0Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "uip0.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            new StubClipboardGateway(),
            new StubForegroundService());
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
    }

    public async ValueTask InitializeAsync() => await _historyService.InitializeAsync();

    public ValueTask DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public void ThemeAppearanceService_UpdatesNestedThemeDictionaries_ForAccentAndSurfaceOpacity()
    {
        var lightDict = new ResourceDictionary
        {
            ["PrimaryBrush"] = new SolidColorBrush(Color.Parse("#900708")),
            ["SurfaceBrush"] = new SolidColorBrush(Color.Parse("#F8F9FA"))
        };
        var darkDict = new ResourceDictionary
        {
            ["PrimaryBrush"] = new SolidColorBrush(Color.Parse("#FFB4AA")),
            ["SurfaceBrush"] = new SolidColorBrush(Color.Parse("#111415"))
        };

        var tokensDict = new ResourceDictionary();
        tokensDict.ThemeDictionaries[ThemeVariant.Light] = lightDict;
        tokensDict.ThemeDictionaries[ThemeVariant.Dark] = darkDict;

        // Simulate App.axaml MergedDictionaries nesting
        var root = new ResourceDictionary();
        root.MergedDictionaries.Add(tokensDict);

        ThemeAppearanceService.ApplyAccentColor(root, "#33628B");

        var updatedLightPrimary = Assert.IsType<SolidColorBrush>(lightDict["PrimaryBrush"]);
        Assert.Equal(Color.Parse("#33628B"), updatedLightPrimary.Color);
        var updatedDarkPrimary = Assert.IsType<SolidColorBrush>(darkDict["PrimaryBrush"]);
        Assert.NotEqual(Color.Parse("#FFB4AA"), updatedDarkPrimary.Color);

        var translucentSettings = new AppSettings
        {
            WindowMaterial = WindowBackdropMaterial.Mica,
            WindowOpacityPercent = 80
        };
        ThemeAppearanceService.ApplySurfaceOpacity(root, translucentSettings);
        var lightSurface = Assert.IsType<SolidColorBrush>(lightDict["SurfaceBrush"]);
        var darkSurface = Assert.IsType<SolidColorBrush>(darkDict["SurfaceBrush"]);
        Assert.Equal((byte)204, lightSurface.Color.A);
        Assert.Equal((byte)204, darkSurface.Color.A);

        var solidSettings = translucentSettings with { WindowMaterial = WindowBackdropMaterial.Solid };
        ThemeAppearanceService.ApplySurfaceOpacity(root, solidSettings);
        Assert.Equal((byte)255, Assert.IsType<SolidColorBrush>(lightDict["SurfaceBrush"]).Color.A);
    }

    [Fact]
    public async Task OnboardingViewModel_HydratesExistingSettings_PreservesCustomIgnoredApps_AndDismissDoesNotSave()
    {
        var initial = _historyService.CurrentSettings with
        {
            HasCompletedOnboarding = true,
            LaunchAtStartup = false,
            LanSyncEnabled = false,
            IgnoredApps = ["1Password.exe", "MyCustomVault.exe"]
        };
        await _historyService.UpdateSettingsAsync(initial);

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var startup = new StubStartupService();
        var vm = new OnboardingViewModel(_historyService, startup, lanSync, _dataTransfer);

        Assert.False(vm.LaunchAtStartup);
        Assert.True(vm.EnablePasswordManagerShield);
        Assert.False(vm.EnableLanDiscovery);

        // Dismiss via close button must NOT overwrite settings
        var dismissed = false;
        vm.Dismissed += (_, _) => dismissed = true;
        vm.LaunchAtStartup = true;
        vm.DismissCommand.Execute(null);
        Assert.True(dismissed);
        Assert.False(_historyService.CurrentSettings.LaunchAtStartup);

        // Completing onboarding preserves custom ignored apps alongside defaults
        vm.LaunchAtStartup = false;
        vm.EnablePasswordManagerShield = true;
        await vm.StartUsingNetClipCommand.ExecuteAsync(null);
        Assert.Contains("MyCustomVault.exe", _historyService.CurrentSettings.IgnoredApps);
        Assert.Contains("1Password.exe", _historyService.CurrentSettings.IgnoredApps);
    }

    [Fact]
    public async Task AboutViewModel_ChecksUpdatesAndExposesReleaseUrl_WithoutMutatingSettings()
    {
        var before = _historyService.CurrentSettings;
        var updateSvc = new StubUpdateCheckService(new UpdateCheckResult(
            Succeeded: true,
            HasUpdate: true,
            CurrentVersion: "1.0.0",
            LatestVersion: "1.2.0",
            ReleaseUrl: "https://github.com/lyxlucky/netclip/releases/tag/v1.2.0",
            ReleaseNotes: null,
            Message: "发现新版本 v1.2.0"));

        var vm = new AboutViewModel(updateSvc);
        Assert.Equal("v1.0.0", vm.CurrentVersionLabel);
        Assert.False(vm.HasLatestReleaseUrl);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.True(vm.HasLatestReleaseUrl);
        Assert.Equal("https://github.com/lyxlucky/netclip/releases/tag/v1.2.0", vm.LatestReleaseUrl);
        Assert.Equal("发现新版本 v1.2.0", vm.UpdateStatusText);
        Assert.Equal(before, _historyService.CurrentSettings);
    }

    [Fact]
    public void ShellFileHelper_OpenExternalUrl_RejectsUnsafeSchemes()
    {
        Assert.False(ShellFileHelper.OpenExternalUrl("", out var err1));
        Assert.NotNull(err1);
        Assert.False(ShellFileHelper.OpenExternalUrl("file:///C:/Windows/System32/calc.exe", out var err2));
        Assert.NotNull(err2);
        Assert.False(ShellFileHelper.OpenExternalUrl("javascript:alert(1)", out var err3));
        Assert.NotNull(err3);
    }

    [Fact]
    public async Task ClearUnpinnedTwoStepConfirmation_RequiresExplicitConfirmAndCanBeCancelled()
    {
        await _historyService.CreateManualTextClipAsync("ordinary clip for tray confirm test");

        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());

        await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmingClearHistory);
        Assert.Contains("1", vm.ClearHistoryConfirmText);

        // Cancelling keeps the history intact
        vm.CancelClearUnpinnedCommand.Execute(null);
        Assert.False(vm.IsConfirmingClearHistory);
        var afterCancel = await _historyService.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Single(afterCancel);

        // Explicit confirm clears it
        await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        await vm.ClearUnpinnedCommand.ExecuteAsync(null);
        Assert.False(vm.IsConfirmingClearHistory);
        var afterConfirm = await _historyService.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Empty(afterConfirm);
    }

    private sealed class StubClipboardGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "test";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }

    private sealed class StubUpdateCheckService(UpdateCheckResult result) : IUpdateCheckService
    {
        public string CurrentVersion => result.CurrentVersion;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default) => Task.FromResult(result);
    }
}
