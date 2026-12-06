using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Fakes;

namespace NetClip.TestKit.Harness;

/// <summary>
/// Isolated, deterministic workspace harness bundling temp directory, SQLite repositories,
/// image storage, FakeTimeProvider, fake clipboard gateway, and core services.
/// Eliminates repetitive boilerplate across unit, integration, and headless UI tests.
/// </summary>
public sealed class NetClipWorkspaceFixture : IAsyncDisposable
{
    public string TempDirectory { get; }
    public string DatabasePath { get; }
    public string ImagesDirectory { get; }
    public string LogsDirectory { get; }
    public string UrlPreviewCacheDirectory { get; }
    public ResolvedStoragePaths StoragePaths { get; }

    public FakeTimeProvider TimeProvider { get; }
    public FakeClipboardGateway Gateway { get; }
    public IForegroundWindowService ForegroundWindowService { get; }
    public IStartupRegistrationService StartupService { get; }
    public IGlobalHotkeyService HotkeyService { get; }

    public SqliteConnectionFactory ConnectionFactory { get; }
    public SqliteClipboardRepository ClipboardRepository { get; }
    public SqliteSettingsRepository SettingsRepository { get; }
    public SqliteLanPeerRepository LanPeerRepository { get; }
    public SqliteUrlPreviewRepository UrlPreviewRepository { get; }
    public LocalImageStorageService ImageStorage { get; }
    public ClipboardHistoryService HistoryService { get; }
    public DataTransferService DataTransferService { get; }

    private NetClipWorkspaceFixture(
        string prefix,
        DateTimeOffset? startUtc,
        IForegroundWindowService? foregroundWindowService,
        IClipboardPrivacyInspector? privacyInspector)
    {
        TempDirectory = Path.Combine(Path.GetTempPath(), $"NetClip_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(TempDirectory);

        DatabasePath = Path.Combine(TempDirectory, "netclip_test.db");
        ImagesDirectory = Path.Combine(TempDirectory, "images");
        LogsDirectory = Path.Combine(TempDirectory, "logs");
        UrlPreviewCacheDirectory = Path.Combine(TempDirectory, "cache", "url_previews");
        Directory.CreateDirectory(ImagesDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(UrlPreviewCacheDirectory);

        StoragePaths = new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: TempDirectory,
            DatabasePath: DatabasePath,
            ImagesDirectory: ImagesDirectory,
            LogsDirectory: LogsDirectory,
            ConfiguredCustomDatabasePath: null,
            UrlPreviewCacheDirectory: UrlPreviewCacheDirectory,
            StoragePointerDirectory: TempDirectory);

        TimeProvider = new FakeTimeProvider(startUtc ?? new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        Gateway = new FakeClipboardGateway();
        ForegroundWindowService = foregroundWindowService ?? SubstituteFactory.CreateForegroundWindowService();
        StartupService = SubstituteFactory.CreateStartupService();
        HotkeyService = SubstituteFactory.CreateGlobalHotkeyService();

        ConnectionFactory = new SqliteConnectionFactory(DatabasePath, pooling: false);
        ClipboardRepository = new SqliteClipboardRepository(ConnectionFactory);
        SettingsRepository = new SqliteSettingsRepository(ConnectionFactory);
        LanPeerRepository = new SqliteLanPeerRepository(ConnectionFactory);
        UrlPreviewRepository = new SqliteUrlPreviewRepository(ConnectionFactory);
        ImageStorage = new LocalImageStorageService(ImagesDirectory);

        HistoryService = new ClipboardHistoryService(
            ClipboardRepository,
            SettingsRepository,
            ImageStorage,
            Gateway,
            ForegroundWindowService,
            TimeProvider,
            privacyInspector);

        DataTransferService = new DataTransferService(ClipboardRepository, ImageStorage);
    }

    public static async Task<NetClipWorkspaceFixture> CreateAsync(
        string prefix = "Test",
        DateTimeOffset? startUtc = null,
        IForegroundWindowService? foregroundWindowService = null,
        IClipboardPrivacyInspector? privacyInspector = null)
    {
        var fixture = new NetClipWorkspaceFixture(prefix, startUtc, foregroundWindowService, privacyInspector);
        await fixture.HistoryService.InitializeAsync().ConfigureAwait(false);
        return fixture;
    }

    public MainWindowViewModel CreateMainWindowViewModel(
        Action<Action>? uiPost = null,
        int searchDebounceMs = 0,
        int pageSize = MainWindowViewModel.DefaultPageSize)
        => new(
            HistoryService,
            ImageStorage,
            HotkeyService,
            StartupService,
            TempDirectory,
            uiPost: uiPost ?? (action => action()),
            timeProvider: TimeProvider,
            searchDebounceMs: searchDebounceMs,
            pageSize: pageSize,
            dataTransferService: DataTransferService,
            storagePaths: StoragePaths);

    public LanSyncService CreateLanSyncService()
        => new(LanPeerRepository, HistoryService, ImageStorage);

    public SettingsViewModel CreateSettingsViewModel(
        ILanSyncService? lanSyncService = null,
        IUrlPreviewService? urlPreviewService = null,
        IFontCatalogProvider? fontCatalogProvider = null,
        ILoggingControlService? loggingControl = null,
        IOcrManagerService? ocrManagerService = null)
        => new(
            HistoryService,
            lanSyncService ?? SubstituteFactory.CreateLanSyncService(),
            DataTransferService,
            StartupService,
            StoragePaths,
            hotkeyService: HotkeyService,
            loggingControl: loggingControl,
            urlPreviewService: urlPreviewService,
            fontCatalogProvider: fontCatalogProvider ?? FakeFontCatalogProvider.CreateDefault(),
            ocrManagerService: ocrManagerService);

    public ValueTask DisposeAsync()
    {
        HistoryService.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(TempDirectory))
            {
                Directory.Delete(TempDirectory, recursive: true);
            }
        }
        catch
        {
            // Ignore transient Windows file lock during test teardown
        }

        return ValueTask.CompletedTask;
    }
}
