using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NSubstitute;

namespace NetClip.TestKit.Fakes;

/// <summary>
/// Centralized NSubstitute factories providing sane default behaviors for NetClip platform/service interfaces.
/// Callers can override any return value or assert Received() calls directly on the returned substitute.
/// </summary>
public static class SubstituteFactory
{
    public static IForegroundWindowService CreateForegroundWindowService(
        nint foregroundHwnd = 0x1000,
        string processName = "TestHost")
    {
        var sub = Substitute.For<IForegroundWindowService>();
        sub.CaptureForegroundWindow().Returns(foregroundHwnd);
        sub.GetLastExternalForegroundWindow().Returns(foregroundHwnd);
        sub.GetForegroundProcessName().Returns(processName);
        sub.GetProcessNameForWindow(Arg.Any<nint>()).Returns(processName);
        sub.RestoreAndPasteAsync(Arg.Any<nint>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        sub.RestoreAndPasteAsync(
                Arg.Any<nint>(),
                Arg.Any<PasteShortcutStyle>(),
                Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new PasteExecutionResult(
                Succeeded: true,
                BlockedByElevation: false,
                TargetProcessName: processName,
                UsedShortcut: call.Arg<PasteShortcutStyle>())));
        sub.IsAnimationsEnabled().Returns(true);
        return sub;
    }

    public static IGlobalHotkeyService CreateGlobalHotkeyService(bool succeedRegistrations = true)
    {
        var sub = Substitute.For<IGlobalHotkeyService>();
        var result = succeedRegistrations
            ? new HotkeyRegistrationResult(true)
            : new HotkeyRegistrationResult(false, "热键已被占用");

        sub.Register(Arg.Any<HotkeyModifiers>(), Arg.Any<string>()).Returns(result);
        sub.RegisterNamed(Arg.Any<string>(), Arg.Any<HotkeyModifiers>(), Arg.Any<string>()).Returns(result);
        return sub;
    }

    public static IStartupRegistrationService CreateStartupService(
        StartupRegistrationState initialState = StartupRegistrationState.Disabled)
    {
        var sub = Substitute.For<IStartupRegistrationService>();
        sub.SetLaunchAtStartup(Arg.Any<bool>(), Arg.Any<string?>()).Returns(true);
        sub.SetLaunchAtStartup(Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string?>()).Returns(true);
        sub.GetStartupState(Arg.Any<string?>()).Returns(initialState);
        return sub;
    }

    public static ILanSyncService CreateLanSyncService(bool isRunning = false)
    {
        var sub = Substitute.For<ILanSyncService>();
        sub.IsRunning.Returns(isRunning);
        sub.ListenPort.Returns(23443);
        sub.LocalDeviceName.Returns("TEST-WORKSTATION");
        sub.LocalDeviceId.Returns("dev-test-001");
        sub.LocalKeyFingerprint.Returns("ABCD-1234");
        sub.GetPeersAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<LanPeer>>([]));
        sub.AddOrUpdatePeerAsync(Arg.Any<LanPeer>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.Arg<LanPeer>()));
        sub.DiscoverPeersAsync(Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DiscoveredLanPeer>>([]));
        sub.TestHandshakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LanHandshakeResult(Success: true, RemoteDeviceName: "PEER", LatencyMs: 4)));
        sub.SendClipToPeerAsync(Arg.Any<LanPeer>(), Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(bool, string?, string?)>((true, null, null)));
        sub.BroadcastClipAsync(Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((1, 0)));
        sub.ComputeKeyFingerprint(Arg.Any<string>()).Returns("ABCD-1234");
        sub.GetRecentTransferLogs().Returns([]);
        sub.DisposeAsync().Returns(ValueTask.CompletedTask);
        return sub;
    }

    public static IUpdateCheckService CreateUpdateCheckService(
        string currentVersion = "1.0.0",
        bool hasUpdate = false,
        string? latestVersion = null)
    {
        var sub = Substitute.For<IUpdateCheckService>();
        sub.CurrentVersion.Returns(currentVersion);
        sub.CheckForUpdatesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UpdateCheckResult(
                Succeeded: true,
                HasUpdate: hasUpdate,
                CurrentVersion: currentVersion,
                LatestVersion: latestVersion ?? currentVersion,
                ReleaseUrl: hasUpdate ? $"https://github.com/lyxlucky/netclip/releases/tag/v{latestVersion}" : null,
                ReleaseNotes: hasUpdate ? "Release notes" : null,
                Message: hasUpdate ? $"发现新版本 v{latestVersion}" : "当前已是最新版本")));
        return sub;
    }

    public static IAppUpdateService CreateAppUpdateService(
        string currentVersion = "1.0.0",
        bool hasUpdate = false,
        string? latestVersion = null,
        UpdateInstallMode installMode = UpdateInstallMode.InnoUser,
        bool includeInstallerAsset = true)
    {
        var resolvedLatest = latestVersion ?? currentVersion;
        var installerAsset = hasUpdate && includeInstallerAsset
            ? new UpdateAssetInfo(
                FileName: "NetClip-Setup-win-x64.exe",
                DownloadUrl: $"https://github.com/lyxlucky/netclip/releases/download/v{resolvedLatest}/NetClip-Setup-win-x64.exe",
                SizeBytes: 42L * 1024 * 1024,
                ExpectedSha256: new string('a', 64))
            : null;

        var checkResult = new UpdateCheckResult(
            Succeeded: true,
            HasUpdate: hasUpdate,
            CurrentVersion: currentVersion,
            LatestVersion: resolvedLatest,
            ReleaseUrl: hasUpdate ? $"https://github.com/lyxlucky/netclip/releases/tag/v{resolvedLatest}" : null,
            ReleaseNotes: hasUpdate ? "## What's New\n- Inno Setup auto-update" : null,
            Message: hasUpdate ? $"发现新版本 v{resolvedLatest}（当前 v{currentVersion}）" : $"当前已是最新版本（v{currentVersion}）",
            InstallerAsset: installerAsset,
            ChecksumsUrl: hasUpdate ? $"https://github.com/lyxlucky/netclip/releases/download/v{resolvedLatest}/SHA256SUMS.txt" : null);

        var capability = new UpdateInstallCapability(
            Mode: installMode,
            CanAutoInstall: installMode is UpdateInstallMode.InnoUser or UpdateInstallMode.InnoMachine,
            RequiresElevation: installMode == UpdateInstallMode.InnoMachine,
            InstallDirectory: @"C:\Users\Test\AppData\Local\Programs\NetClip",
            Reason: installMode == UpdateInstallMode.InnoUser
                ? "用户级安装版：支持应用内免提权一键静默自动更新。"
                : "当前为便携版本。");

        var sub = Substitute.For<IAppUpdateService>();
        sub.CurrentVersion.Returns(currentVersion);
        sub.LatestCheckResult.Returns(hasUpdate ? checkResult : null);
        sub.GetInstallCapability().Returns(capability);
        sub.CheckForUpdatesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(checkResult));
        return sub;
    }

    public static IUrlPreviewService CreateUrlPreviewService(UrlPreviewCacheStats? stats = null)
    {
        var sub = Substitute.For<IUrlPreviewService>();
        sub.GetCacheStatsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(stats ?? new UrlPreviewCacheStats(0, 0)));
        sub.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new UrlPreviewRecord
            {
                CanonicalUrl = call.Arg<string>(),
                Status = UrlPreviewStatus.Succeeded,
                Title = "Mock Preview Title",
                Description = "Mock Preview Description",
                SiteName = "Example",
                FetchedAtUtc = DateTimeOffset.UtcNow,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
                LastAccessedAtUtc = DateTimeOffset.UtcNow
            }));
        return sub;
    }
}
