using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class StorageMigrationRestartTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;

    public StorageMigrationRestartTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipMigRestartTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "source.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: true);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo, _settingsRepo, _imageStorage, new StubGateway(), new StubForegroundService());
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
    public async Task LanSync_StartAsync_RecoversFromTransientPortReleaseDuringRestart()
    {
        var port = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();

        // Simulate previous NetClip process still closing its ExclusiveAddressUse TCP listener (~120ms after spawn)
        var blocker = new TcpListener(IPAddress.Any, port);
        if (OperatingSystem.IsWindows())
        {
            blocker.Server.ExclusiveAddressUse = true;
        }
        blocker.Start();

        _ = Task.Run(async () =>
        {
            await Task.Delay(120);
            try { blocker.Stop(); } catch { }
            try { blocker.Dispose(); } catch { }
        });

        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        LanSyncErrorState? reportedError = null;
        lan.SyncErrorOccurred += (_, err) => reportedError = err;

        await lan.StartAsync(port, key, "RESTARTED-NODE");

        Assert.True(lan.IsRunning, $"Expected LAN listener to recover once transient port lock released, got error: {lan.LastError?.ErrorCode} {lan.LastError?.ErrorMessage}");
        Assert.Null(lan.LastError);
        Assert.Null(reportedError);
    }

    [Fact]
    public async Task MainWindowViewModel_PortBindFailed_RetryActiveLanErrorRestartsListenerAndClearsBanner()
    {
        var port = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with
        {
            LanSyncEnabled = true,
            LanSyncPort = port,
            LanSyncSharedKey = key,
            LanDeviceName = "WB-RETRY-NODE"
        });

        using var blocker = new TcpListener(IPAddress.Any, port);
        if (OperatingSystem.IsWindows())
        {
            blocker.Server.ExclusiveAddressUse = true;
        }
        blocker.Start();

        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await lan.StartAsync(port, key, "WB-RETRY-NODE");
        Assert.False(lan.IsRunning);
        Assert.Equal("PORT_BIND_FAILED", lan.LastError?.ErrorCode);

        using var mainVm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new NoOpStartupRegistrationService(),
            _tempDir,
            uiPost: a => a());
        mainVm.AttachFluentServices(lan);
        await mainVm.RefreshLanPeersAsync();

        Assert.True(mainVm.HasLanSyncError);
        Assert.True(mainVm.IsActiveLanErrorPortBind);
        Assert.Equal("本地监听端口绑定失败", mainVm.LanErrorCardHeadline);
        Assert.Equal("监听地址: ", mainVm.LanErrorEndpointPrefix);
        Assert.Equal("调整监听端口", mainVm.LanErrorSecondaryActionLabel);
        Assert.Equal("重试启动监听", mainVm.LanErrorPrimaryActionLabel);

        // Release blocker and retry from Workbench error banner
        blocker.Stop();
        await mainVm.RetryActiveLanErrorCommand.ExecuteAsync(null);

        Assert.True(lan.IsRunning);
        Assert.False(mainVm.HasLanSyncError);
        Assert.Null(mainVm.ActiveLanSyncError);
        Assert.False(mainVm.IsActiveLanErrorPortBind);
    }

    [Fact]
    public async Task StorageMigration_RestartCoordinator_ReleasesLanPortBeforeSpawn_AndMigratedInstanceStartsCleanly()
    {
        var stdDir = Path.Combine(_tempDir, "std");
        var dstDir = Path.Combine(_tempDir, "migrated");
        Directory.CreateDirectory(stdDir);
        var srcDb = Path.Combine(stdDir, "netclip.db");

        ISecretProtector protector = OperatingSystem.IsWindows()
            ? new WindowsDpapiSecretProtector()
            : NullSecretProtector.Instance;

        var srcFactory = new SqliteConnectionFactory(srcDb, pooling: true);
        var srcRepo = new SqliteClipboardRepository(srcFactory);
        var srcSettingsRepo = new SqliteSettingsRepository(srcFactory, protector);
        var srcPeerRepo = new SqliteLanPeerRepository(srcFactory, protector);
        var srcImg = new LocalImageStorageService(Path.Combine(stdDir, "images"));
        using var srcHistory = new ClipboardHistoryService(srcRepo, srcSettingsRepo, srcImg, new StubGateway(), new StubForegroundService());
        await srcHistory.InitializeAsync();

        var port = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();
        var deviceId = Guid.NewGuid().ToString("N");
        await srcHistory.UpdateSettingsAsync(srcHistory.CurrentSettings with
        {
            LanSyncEnabled = true,
            LanSyncPort = port,
            LanSyncSharedKey = key,
            LanDeviceName = "MIGRATED-PC",
            LanDeviceId = deviceId
        });
        await srcPeerRepo.UpsertAsync(new LanPeer
        {
            DeviceName = "TRUSTED-PEER",
            Host = "192.168.1.88",
            Port = port,
            SharedKey = key,
            KeyFingerprint = LanCryptoHelper.ComputeFingerprint(key)
        });
        await srcHistory.CreateManualTextClipAsync("Clip before migration");

        // Old instance is actively listening on LAN Sync TCP port
        await using var oldLan = new LanSyncService(srcPeerRepo, srcHistory, srcImg);
        await oldLan.StartAsync(port, key, "MIGRATED-PC");
        Assert.True(oldLan.IsRunning);

        // Migrate DB while WAL & LAN Sync are live
        var currentPaths = new ResolvedStoragePaths(
            false, stdDir, srcDb, Path.Combine(stdDir, "images"), Path.Combine(stdDir, "logs"), null, StoragePointerDirectory: stdDir);
        var migRes = await StoragePathResolver.MigrateStorageDataAsync(currentPaths, dstDir, stdDir);
        Assert.True(migRes.Succeeded, migRes.Message);

        // Execute restart handoff via ProcessRestartHelper: old LAN listener MUST stop before new process starts
        var events = new List<string>();
        var shutdownInvoked = false;
        LanSyncService? restartedLan = null;
        ClipboardHistoryService? restartedHistory = null;

        try
        {
            var ok = ProcessRestartHelper.ExecuteRestart(
                releaseResourcesBeforeSpawn: () =>
                {
                    events.Add("release");
                    Task.Run(() => oldLan.StopAsync()).Wait(TimeSpan.FromSeconds(3));
                    SqliteConnection.ClearAllPools();
                },
                startNewProcess: () =>
                {
                    events.Add("spawn");
                    Assert.False(oldLan.IsRunning);

                    var resolvedAfter = StoragePathResolver.Resolve(appBaseDirectory: _tempDir, defaultDataDirectory: stdDir);
                    Assert.Equal(migRes.TargetDatabasePath, resolvedAfter.DatabasePath);

                    var dstFactory = new SqliteConnectionFactory(resolvedAfter.DatabasePath, pooling: true);
                    var dstRepo = new SqliteClipboardRepository(dstFactory);
                    var dstSettingsRepo = new SqliteSettingsRepository(dstFactory, protector);
                    var dstPeerRepo = new SqliteLanPeerRepository(dstFactory, protector);
                    var dstImg = new LocalImageStorageService(resolvedAfter.ImagesDirectory);
                    restartedHistory = new ClipboardHistoryService(dstRepo, dstSettingsRepo, dstImg, new StubGateway(), new StubForegroundService());
                    restartedHistory.InitializeAsync().GetAwaiter().GetResult();

                    var s = restartedHistory.CurrentSettings;
                    Assert.True(s.LanSyncEnabled);
                    Assert.Equal(port, s.LanSyncPort);
                    Assert.Equal(key, s.LanSyncSharedKey);
                    Assert.Equal(deviceId, s.LanDeviceId);

                    restartedLan = new LanSyncService(dstPeerRepo, restartedHistory, dstImg);
                    restartedLan.StartAsync(s.LanSyncPort, s.LanSyncSharedKey, s.LanDeviceName).GetAwaiter().GetResult();
                    return true;
                },
                releaseSingleInstanceAndShutdown: () =>
                {
                    events.Add("shutdown");
                    shutdownInvoked = true;
                });

            Assert.True(ok);
            Assert.True(shutdownInvoked);
            Assert.Equal(["release", "spawn", "shutdown"], events);
            Assert.NotNull(restartedLan);
            Assert.True(restartedLan!.IsRunning);
            Assert.Null(restartedLan.LastError);

            var peersAfter = await restartedLan.GetPeersAsync();
            Assert.Single(peersAfter);
            Assert.Equal(key, peersAfter[0].SharedKey);
        }
        finally
        {
            if (restartedLan is not null) await restartedLan.DisposeAsync();
            restartedHistory?.Dispose();
        }

        // Verify rollback path when spawning the new process fails
        var rollbackCalled = false;
        var shutdownOnFail = false;
        var failResult = ProcessRestartHelper.ExecuteRestart(
            releaseResourcesBeforeSpawn: () => { },
            startNewProcess: () => throw new IOException("spawn failed"),
            releaseSingleInstanceAndShutdown: () => shutdownOnFail = true,
            onStartFailedRollback: ex =>
            {
                rollbackCalled = true;
                Assert.IsType<IOException>(ex);
            });
        Assert.False(failResult);
        Assert.True(rollbackCalled);
        Assert.False(shutdownOnFail);
    }

    [Fact]
    public async Task ServiceProvider_DisposeSafely_DisposesAsyncOnlyLanSyncServiceWithoutThrowing()
    {
        var port = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();

        var services = new ServiceCollection();
        services.AddSingleton(_factory);
        services.AddSingleton<IClipboardRepository>(_repo);
        services.AddSingleton<ISettingsRepository>(_settingsRepo);
        services.AddSingleton<ILanPeerRepository>(_peerRepo);
        services.AddSingleton<IImageStorageService>(_imageStorage);
        services.AddSingleton<IClipboardGateway>(new StubGateway());
        services.AddSingleton<IForegroundWindowService>(new StubForegroundService());
        services.AddSingleton<IClipboardHistoryService>(_historyService);
        services.AddSingleton<ILanSyncService, LanSyncService>();

        var sp = services.BuildServiceProvider();
        var lan = sp.GetRequiredService<ILanSyncService>();
        await lan.StartAsync(port, key, "SP-DISPOSE-NODE");
        Assert.True(lan.IsRunning);

        // DisposeServiceProviderSafely uses DisposeAsync so IAsyncDisposable-only LanSyncService does NOT throw InvalidOperationException
        var disposeErr = ProcessRestartHelper.DisposeServiceProviderSafely(sp);
        Assert.Null(disposeErr);
        Assert.False(lan.IsRunning);

        // Port must be immediately re-bindable after safe container teardown
        using var verifyBind = new TcpListener(IPAddress.Any, port);
        if (OperatingSystem.IsWindows()) verifyBind.Server.ExclusiveAddressUse = true;
        verifyBind.Start();
        verifyBind.Stop();
    }

    [Fact]
    public void SingleInstanceGuard_Dispose_IsIdempotentAcrossRestartAndProgramFinally()
    {
        var token = Guid.NewGuid().ToString("N");
        var mutexName = $@"Local\NetClip_TestMutex_{token}";
        var eventName = $@"Local\NetClip_TestEvent_{token}";

        var guard = new SingleInstanceGuard(mutexName, eventName);
        Assert.True(guard.IsPrimaryInstance);

        // First Dispose (called inside RestartApplication)
        guard.Dispose();
        // Second Dispose (called by Program.Main's `using var instanceGuard` on exit) must NOT throw ObjectDisposedException
        var ex = Record.Exception(() => guard.Dispose());
        Assert.Null(ex);

        // A restarted replacement process must immediately acquire primary ownership
        using var nextGuard = new SingleInstanceGuard(mutexName, eventName);
        Assert.True(nextGuard.IsPrimaryInstance);
    }

    [Fact]
    public void ProcessRestartHelper_BuildStartInfo_ParseWaitPid_AndWaitForExitingProcess()
    {
        var exePath = Path.Combine(_tempDir, "NetClip.exe");
        var psi = ProcessRestartHelper.BuildRestartProcessStartInfo(exePath, 4242);
        Assert.Equal(exePath, psi.FileName);
        Assert.False(psi.UseShellExecute);
        Assert.Equal([ProcessRestartHelper.WaitPidArgument, "4242"], psi.ArgumentList.ToArray());

        Assert.True(ProcessRestartHelper.TryParseWaitPid(["--wait-pid", "9876"], out var pid1));
        Assert.Equal(9876, pid1);
        Assert.True(ProcessRestartHelper.TryParseWaitPid(["--wait-pid=5432"], out var pid2));
        Assert.Equal(5432, pid2);
        Assert.False(ProcessRestartHelper.TryParseWaitPid(["--wait-pid", Environment.ProcessId.ToString()], out _));
        Assert.False(ProcessRestartHelper.TryParseWaitPid(["--wait-pid", "-5"], out _));
        Assert.False(ProcessRestartHelper.TryParseWaitPid(["--minimized"], out _));

        // Spawn a quick real process and verify WaitForParentExitIfRequested waits cleanly until it exits
        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "--version",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        Assert.NotNull(child);

        var waited = ProcessRestartHelper.WaitForParentExitIfRequested(
            [ProcessRestartHelper.WaitPidArgument, child!.Id.ToString()],
            timeout: TimeSpan.FromSeconds(5),
            expectedProcessName: "dotnet");
        Assert.True(waited);
        Assert.True(child.HasExited);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class StubGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "TestApp";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
