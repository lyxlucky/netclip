using System.Net;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Updates;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class AutoUpdateAndInstallerTests : IDisposable
{
    private readonly string _tempDir;

    public AutoUpdateAndInstallerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_AutoUpdateTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void ParseLatestReleaseJson_ExtractsInnoInstallerDigestAndChecksumsAsset()
    {
        var expectedSha = new string('a', 64);
        var json = $$"""
        {
          "tag_name": "v1.3.0",
          "html_url": "https://github.com/lyxlucky/netclip/releases/tag/v1.3.0",
          "body": "- Added Inno Setup auto-update",
          "assets": [
            {
              "name": "NetClip-win-x64-net10.zip",
              "browser_download_url": "https://github.com/lyxlucky/netclip/releases/download/v1.3.0/NetClip-win-x64-net10.zip",
              "size": 36000000
            },
            {
              "name": "../NetClip-Setup-win-x64.exe",
              "browser_download_url": "https://github.com/lyxlucky/netclip/releases/download/v1.3.0/evil.exe",
              "size": 100
            },
            {
              "name": "NetClip-Setup-win-x64.exe",
              "browser_download_url": "https://github.com/lyxlucky/netclip/releases/download/v1.3.0/NetClip-Setup-win-x64.exe",
              "size": 48123456,
              "digest": "sha256:{{expectedSha}}"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/lyxlucky/netclip/releases/download/v1.3.0/SHA256SUMS.txt",
              "size": 320
            }
          ]
        }
        """;

        var result = GitHubUpdateCheckService.ParseLatestReleaseJson(json, "1.0.0");

        result.Succeeded.Should().BeTrue();
        result.HasUpdate.Should().BeTrue();
        result.LatestVersion.Should().Be("1.3.0");
        result.InstallerAsset.Should().NotBeNull();
        result.InstallerAsset!.FileName.Should().Be("NetClip-Setup-win-x64.exe");
        result.InstallerAsset.SizeBytes.Should().Be(48123456);
        result.InstallerAsset.ExpectedSha256.Should().Be(expectedSha);
        result.ChecksumsUrl.Should().Be("https://github.com/lyxlucky/netclip/releases/download/v1.3.0/SHA256SUMS.txt");
    }

    [Theory]
    [InlineData("https://github.com/lyxlucky/netclip/releases/download/v1.2.0/NetClip-Setup-win-x64.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-123/setup.exe", true)]
    [InlineData("https://release-assets.githubusercontent.com/file.exe", true)]
    [InlineData("http://github.com/lyxlucky/netclip/releases/download/v1.2.0/NetClip-Setup-win-x64.exe", false)]
    [InlineData("https://evil.example.com/NetClip-Setup-win-x64.exe", false)]
    [InlineData("https://github.com.evil.example/NetClip-Setup-win-x64.exe", false)]
    [InlineData("https://user:pass@github.com/NetClip-Setup-win-x64.exe", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("", false)]
    public void IsAllowedDownloadUrl_EnforcesHttpsAndGitHubAllowlist(string url, bool expected)
    {
        GitHubUpdateCheckService.IsAllowedDownloadUrl(url).Should().Be(expected);
    }

    [Fact]
    public void TryParseSha256FromChecksumsFile_SupportsStandardAndBinaryFormats()
    {
        var hashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var hashB = "FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210";
        var content = $"""
            # NetClip release checksums
            {hashA}  NetClip-win-x64-net10.zip
            {hashB} *./dist/NetClip-Setup-win-x64.exe
            """;

        GitHubUpdateCheckService.TryParseSha256FromChecksumsFile(content, "NetClip-Setup-win-x64.exe", out var parsed)
            .Should().BeTrue();
        parsed.Should().Be(hashB.ToLowerInvariant());

        GitHubUpdateCheckService.TryParseSha256FromChecksumsFile(content, "missing.exe", out _)
            .Should().BeFalse();

        // Single bare hash file fallback
        GitHubUpdateCheckService.TryParseSha256FromChecksumsFile(hashA + "\n", "anything.exe", out var bare)
            .Should().BeTrue();
        bare.Should().Be(hashA);
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_FollowsGitHubRedirect_VerifiesSha256_AndReusesCache()
    {
        var fakePe = CreateFakePePayload(128 * 1024);
        var sha256 = Convert.ToHexString(SHA256.HashData(fakePe)).ToLowerInvariant();
        var stagingDir = Path.Combine(_tempDir, "staging");
        var installerRequestCount = 0;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{sha256}  NetClip-Setup-win-x64.exe\n", Encoding.UTF8)
                });
            }

            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/assets/NetClip-Setup-win-x64.exe");
                return Task.FromResult(redirect);
            }

            if (url.StartsWith("https://objects.githubusercontent.com/", StringComparison.Ordinal))
            {
                installerRequestCount++;
                var content = new ByteArrayContent(fakePe);
                content.Headers.ContentLength = fakePe.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var loggerProvider = new TestInMemoryLoggerProvider();
        using var http = new HttpClient(handler);
        var service = new GitHubUpdateCheckService(
            currentVersion: "1.0.0",
            httpClient: http,
            logger: loggerProvider.CreateLogger<GitHubUpdateCheckService>(),
            updatesStagingDirectory: stagingDir,
            installCapabilityDetector: () => new UpdateInstallCapability(
                UpdateInstallMode.InnoUser, true, false, @"C:\Users\Dev\AppData\Local\Programs\NetClip", "ok"));

        var update = new UpdateCheckResult(
            Succeeded: true,
            HasUpdate: true,
            CurrentVersion: "1.0.0",
            LatestVersion: "1.4.0",
            ReleaseUrl: "https://github.com/lyxlucky/netclip/releases/tag/v1.4.0",
            ReleaseNotes: "Notes",
            Message: "发现新版本 v1.4.0",
            InstallerAsset: new UpdateAssetInfo(
                "NetClip-Setup-win-x64.exe",
                "https://github.com/lyxlucky/netclip/releases/download/v1.4.0/NetClip-Setup-win-x64.exe",
                fakePe.Length),
            ChecksumsUrl: "https://github.com/lyxlucky/netclip/releases/download/v1.4.0/SHA256SUMS.txt");

        var reportedProgress = new List<UpdateDownloadProgress>();
        var progress = new SyncProgress<UpdateDownloadProgress>(reportedProgress.Add);

        var res1 = await service.DownloadAndVerifyUpdateAsync(update, progress);

        res1.Succeeded.Should().BeTrue();
        res1.VerifiedSha256.Should().Be(sha256);
        res1.InstallerFilePath.Should().NotBeNull();
        File.Exists(res1.InstallerFilePath!).Should().BeTrue();
        installerRequestCount.Should().Be(1);
        reportedProgress.Should().NotBeEmpty();
        reportedProgress[^1].Percentage.Should().Be(100.0);
        loggerProvider.Entries.Should().Contain(r => r.EventId.Id == 8011);

        // Second download should verify and reuse cached verified installer without hitting network again
        var res2 = await service.DownloadAndVerifyUpdateAsync(update);
        res2.Succeeded.Should().BeTrue();
        res2.InstallerFilePath.Should().Be(res1.InstallerFilePath);
        installerRequestCount.Should().Be(1);

        // Verify installer launch plan builds safe Inno Setup arguments
        service.TryCreateInstallerLaunchPlan(
            res1.InstallerFilePath!,
            currentProcessId: 4242,
            launchMinimizedAfterUpdate: false,
            out var plan,
            out var planError).Should().BeTrue(planError);

        plan.Should().NotBeNull();
        plan!.UseShellExecute.Should().BeTrue();
        plan.Arguments.Should().Contain(["/SP-", "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/LAUNCHAFTERUPDATE", "/WAITPID=4242"]);
        plan.Arguments.Should().NotContain("/LAUNCHMINIMIZED");

        // Launch plan with minimized flag
        service.TryCreateInstallerLaunchPlan(
            res1.InstallerFilePath!,
            currentProcessId: 4242,
            launchMinimizedAfterUpdate: true,
            out var minPlan,
            out _).Should().BeTrue();
        minPlan!.Arguments.Should().Contain("/LAUNCHMINIMIZED");
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_RejectsChecksumMismatch_MissingChecksum_BadRedirect_AndNonPeFile()
    {
        var fakePe = CreateFakePePayload(8192);
        var wrongHash = new string('0', 64);
        var stagingDir = Path.Combine(_tempDir, "security_staging");

        // 1. Checksum mismatch
        var mismatchHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakePe) }));
        var loggerProvider = new TestInMemoryLoggerProvider();
        using var mismatchHttp = new HttpClient(mismatchHandler);
        var mismatchSvc = new GitHubUpdateCheckService("1.0.0", httpClient: mismatchHttp, logger: loggerProvider.CreateLogger<GitHubUpdateCheckService>(), updatesStagingDirectory: stagingDir);

        var mismatchUpdate = new UpdateCheckResult(
            true, true, "1.0.0", "1.5.0", "https://github.com/lyxlucky/netclip/releases/tag/v1.5.0", null, "new",
            new UpdateAssetInfo("NetClip-Setup-win-x64.exe", "https://github.com/lyxlucky/netclip/releases/download/v1.5.0/NetClip-Setup-win-x64.exe", fakePe.Length, ExpectedSha256: wrongHash));

        var mismatchRes = await mismatchSvc.DownloadAndVerifyUpdateAsync(mismatchUpdate);
        mismatchRes.Succeeded.Should().BeFalse();
        mismatchRes.Message.Should().Contain("校验").And.NotContain("SHA-256");
        loggerProvider.Entries.Should().Contain(r => r.EventId.Id == 8013);
        Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories).Should().BeEmpty();

        // 2. Missing SHA-256 metadata fails safe without exposing SHA-256 jargon
        var missingHashUpdate = mismatchUpdate with
        {
            InstallerAsset = mismatchUpdate.InstallerAsset! with { ExpectedSha256 = null },
            ChecksumsUrl = null
        };
        var missingRes = await mismatchSvc.DownloadAndVerifyUpdateAsync(missingHashUpdate);
        missingRes.Succeeded.Should().BeFalse();
        missingRes.Message.Should().Contain("校验").And.NotContain("SHA-256");
        loggerProvider.Entries.Should().Contain(r => r.EventId.Id == 8012);

        // 3. Redirect to disallowed third-party host is blocked without exposing allowlist jargon
        var badRedirectHandler = new FakeHttpMessageHandler((_, _) =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://malicious.example.com/NetClip-Setup-win-x64.exe");
            return Task.FromResult(r);
        });
        using var badRedirectHttp = new HttpClient(badRedirectHandler);
        var badRedirectSvc = new GitHubUpdateCheckService("1.0.0", httpClient: badRedirectHttp, logger: loggerProvider.CreateLogger<GitHubUpdateCheckService>(), updatesStagingDirectory: stagingDir);
        var validHash = Convert.ToHexString(SHA256.HashData(fakePe)).ToLowerInvariant();
        var redirectRes = await badRedirectSvc.DownloadAndVerifyUpdateAsync(
            mismatchUpdate with { InstallerAsset = mismatchUpdate.InstallerAsset! with { ExpectedSha256 = validHash } });
        redirectRes.Succeeded.Should().BeFalse();
        redirectRes.Message.Should().Contain("安全").And.NotContain("白名单").And.NotContain("HTTPS");
        loggerProvider.Entries.Should().Contain(r => r.EventId.Id == 8034);

        // 4. Non-PE payload is rejected even if SHA-256 matches without exposing PE header jargon
        var nonPeBytes = Encoding.UTF8.GetBytes("<html>not a windows executable</html>");
        var nonPeHash = Convert.ToHexString(SHA256.HashData(nonPeBytes)).ToLowerInvariant();
        var nonPeHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(nonPeBytes) }));
        using var nonPeHttp = new HttpClient(nonPeHandler);
        var nonPeSvc = new GitHubUpdateCheckService("1.0.0", httpClient: nonPeHttp, logger: loggerProvider.CreateLogger<GitHubUpdateCheckService>(), updatesStagingDirectory: stagingDir);
        var nonPeRes = await nonPeSvc.DownloadAndVerifyUpdateAsync(
            mismatchUpdate with { InstallerAsset = mismatchUpdate.InstallerAsset! with { SizeBytes = nonPeBytes.Length, ExpectedSha256 = nonPeHash } });
        nonPeRes.Succeeded.Should().BeFalse();
        nonPeRes.Message.Should().Contain("校验").And.NotContain("PE");
    }

    [Fact]
    public void DetectInstallCapability_ClassifiesAllInstallModesAccurately()
    {
        var userInstallDir = Path.Combine(_tempDir, "LocalPrograms", "NetClip");
        var machineInstallDir = Path.Combine(_tempDir, "ProgramFiles", "NetClip");
        var zipPortableDir = Path.Combine(_tempDir, "ZipCopy");
        Directory.CreateDirectory(userInstallDir);
        Directory.CreateDirectory(machineInstallDir);
        Directory.CreateDirectory(zipPortableDir);
        File.WriteAllBytes(Path.Combine(userInstallDir, "unins000.exe"), CreateFakePePayload(64));
        File.WriteAllBytes(Path.Combine(machineInstallDir, "unins000.exe"), CreateFakePePayload(64));

        var programFilesRoot = Path.Combine(_tempDir, "ProgramFiles");

        // Non-Windows
        GitHubUpdateCheckService.DetectInstallCapability(false, false, "/usr/bin/netclip", userInstallDir)
            .Mode.Should().Be(UpdateInstallMode.Unsupported);

        // Portable flag
        GitHubUpdateCheckService.DetectInstallCapability(true, true, Path.Combine(userInstallDir, "NetClip.exe"), userInstallDir)
            .Mode.Should().Be(UpdateInstallMode.Portable);

        // Dev host dotnet.exe
        GitHubUpdateCheckService.DetectInstallCapability(true, false, @"C:\Program Files\dotnet\dotnet.exe", userInstallDir)
            .Mode.Should().Be(UpdateInstallMode.Development);

        // Extracted zip without unins000.exe
        GitHubUpdateCheckService.DetectInstallCapability(true, false, Path.Combine(zipPortableDir, "NetClip.exe"), zipPortableDir)
            .Mode.Should().Be(UpdateInstallMode.Portable);

        // Per-user Inno Setup install
        var userCap = GitHubUpdateCheckService.DetectInstallCapability(
            true, false, Path.Combine(userInstallDir, "NetClip.exe"), userInstallDir, programFilesRoot);
        userCap.Mode.Should().Be(UpdateInstallMode.InnoUser);
        userCap.CanAutoInstall.Should().BeTrue();
        userCap.RequiresElevation.Should().BeFalse();

        // Machine-wide Inno Setup install
        var machineCap = GitHubUpdateCheckService.DetectInstallCapability(
            true, false, Path.Combine(machineInstallDir, "NetClip.exe"), machineInstallDir, programFilesRoot);
        machineCap.Mode.Should().Be(UpdateInstallMode.InnoMachine);
        machineCap.CanAutoInstall.Should().BeTrue();
        machineCap.RequiresElevation.Should().BeTrue();
    }

    [Fact]
    public void TryCreateInstallerLaunchPlan_RejectsExecutableOutsideStagingDirectory()
    {
        var stagingDir = Path.Combine(_tempDir, "launch_staging");
        Directory.CreateDirectory(stagingDir);
        var outsideExe = Path.Combine(_tempDir, "outside.exe");
        File.WriteAllBytes(outsideExe, CreateFakePePayload(128));

        var svc = new GitHubUpdateCheckService(
            currentVersion: "1.0.0",
            updatesStagingDirectory: stagingDir,
            installCapabilityDetector: () => new UpdateInstallCapability(
                UpdateInstallMode.InnoUser, true, false, @"C:\Users\Dev\AppData\Local\Programs\NetClip", "ok"));

        svc.TryCreateInstallerLaunchPlan(outsideExe, 1234, false, out var plan, out var err)
            .Should().BeFalse();
        plan.Should().BeNull();
        err.Should().NotBeNullOrWhiteSpace().And.NotContain("暂存目录");
    }

    [Fact]
    public void CleanupStaleUpdateDownloads_RemovesCurrentOrOlderVersionsAndPartFiles_PreservesNewer()
    {
        var stagingDir = Path.Combine(_tempDir, "cleanup_staging");
        var oldDir = Path.Combine(stagingDir, "1.0.0");
        var curDir = Path.Combine(stagingDir, "1.2.0");
        var newerDir = Path.Combine(stagingDir, "1.3.0");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(curDir);
        Directory.CreateDirectory(newerDir);

        File.WriteAllBytes(Path.Combine(oldDir, "NetClip-Setup-win-x64.exe"), CreateFakePePayload(64));
        File.WriteAllBytes(Path.Combine(curDir, "NetClip-Setup-win-x64.exe"), CreateFakePePayload(64));
        var keptInstaller = Path.Combine(newerDir, "NetClip-Setup-win-x64.exe");
        var stalePart = Path.Combine(newerDir, "NetClip-Setup-win-x64.exe.abc.part");
        File.WriteAllBytes(keptInstaller, CreateFakePePayload(64));
        File.WriteAllBytes(stalePart, [1, 2, 3]);

        var svc = new GitHubUpdateCheckService(currentVersion: "1.2.0", updatesStagingDirectory: stagingDir);
        svc.CleanupStaleUpdateDownloads();

        Directory.Exists(oldDir).Should().BeFalse();
        Directory.Exists(curDir).Should().BeFalse();
        Directory.Exists(newerDir).Should().BeTrue();
        File.Exists(keptInstaller).Should().BeTrue();
        File.Exists(stalePart).Should().BeFalse();
    }

    [Fact]
    public void InnoSetupScripts_HaveUtf8Bom_AndMatchAppMutexAndUpgradeSwitches()
    {
        var repoRoot = LocateRepoRoot();
        var issPath = Path.Combine(repoRoot, "installer", "NetClip.iss");
        var islPath = Path.Combine(repoRoot, "installer", "Languages", "ChineseSimplified.isl");
        var ps1Path = Path.Combine(repoRoot, "scripts", "build-installer.ps1");

        File.Exists(issPath).Should().BeTrue();
        File.Exists(islPath).Should().BeTrue();
        File.Exists(ps1Path).Should().BeTrue();

        // Inno Setup 6 requires UTF-8 BOM for non-ASCII Chinese text
        foreach (var path in new[] { issPath, islPath })
        {
            var bytes = File.ReadAllBytes(path);
            bytes.Length.Should().BeGreaterThanOrEqualTo(3);
            bytes[0].Should().Be(0xEF, "{0} must have UTF-8 BOM for Inno Setup 6", Path.GetFileName(path));
            bytes[1].Should().Be(0xBB);
            bytes[2].Should().Be(0xBF);
        }

        var issContent = File.ReadAllText(issPath, Encoding.UTF8);
        issContent.Should().Contain(@"AppMutex=Local\NetClip_SingleInstance_Mutex_v1");
        issContent.Should().Contain("PrivilegesRequired=lowest");
        issContent.Should().Contain("PrivilegesRequiredOverridesAllowed=dialog");
        issContent.Should().Contain("LAUNCHAFTERUPDATE");
        issContent.Should().Contain("WAITPID");
        issContent.Should().Contain("NetClip-Setup-win-x64");
    }

    internal static byte[] CreateFakePePayload(int length)
    {
        var bytes = new byte[Math.Max(2, length)];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        for (var i = 2; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i * 31 % 251);
        }

        return bytes;
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetClip.sln.");
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}

[Trait(TestCategories.Key, TestCategories.Integration)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class AutoUpdateViewModelIntegrationTests
{
    [Fact]
    public async Task AboutViewModel_And_TrayPopoverViewModel_CoordinateAutoUpdateLifecycle()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("AutoUpdateVm");
        var fakePe = AutoUpdateAndInstallerTests.CreateFakePePayload(32 * 1024);
        var sha256 = Convert.ToHexString(SHA256.HashData(fakePe)).ToLowerInvariant();
        var stagingDir = Path.Combine(ws.TempDirectory, "vm_staging");

        var latestJson = $$"""
        {
          "tag_name": "v2.0.0",
          "html_url": "https://github.com/lyxlucky/netclip/releases/tag/v2.0.0",
          "body": "Major update with Inno Setup auto-updater",
          "assets": [
            {
              "name": "NetClip-Setup-win-x64.exe",
              "browser_download_url": "https://github.com/lyxlucky/netclip/releases/download/v2.0.0/NetClip-Setup-win-x64.exe",
              "size": {{fakePe.Length}},
              "digest": "sha256:{{sha256}}"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/releases/latest", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(latestJson, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakePe)
            });
        });

        using var http = new HttpClient(handler);
        var updateSvc = new GitHubUpdateCheckService(
            currentVersion: "1.0.0",
            endpointUrl: "https://api.github.com/repos/lyxlucky/netclip/releases/latest",
            httpClient: http,
            updatesStagingDirectory: stagingDir,
            installCapabilityDetector: () => new UpdateInstallCapability(
                UpdateInstallMode.InnoUser, true, false, @"C:\Users\Dev\AppData\Local\Programs\NetClip", "ok"));

        using var trayVm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            SubstituteFactory.CreateLanSyncService(),
            updateSvc,
            uiPost: a => a(),
            timeProvider: ws.TimeProvider);

        trayVm.HasAvailableUpdate.Should().BeFalse();

        // Simulate background startup update check
        var checkRes = await updateSvc.CheckForUpdatesAsync();
        checkRes.HasUpdate.Should().BeTrue();
        trayVm.HasAvailableUpdate.Should().BeTrue();
        trayVm.AvailableUpdateBadgeText.Should().Be("有新版 v2.0.0");

        // Opening AboutDialog immediately hydrates from cached background check result
        string? launchedPath = null;
        var shouldSucceedLaunch = false;
        using var aboutVm = new AboutViewModel(
            updateSvc,
            ws.StoragePaths,
            launchInstaller: (string path, out string? err) =>
            {
                launchedPath = path;
                if (!shouldSucceedLaunch)
                {
                    err = "用户取消了 UAC 确认";
                    return false;
                }

                err = null;
                return true;
            });

        aboutVm.HasUpdateAvailable.Should().BeTrue();
        aboutVm.CanAutoInstallUpdate.Should().BeTrue();
        aboutVm.HasReleaseNotes.Should().BeTrue();
        aboutVm.InstallModeBadgeText.Should().Contain("安装版");

        // First install attempt downloads, verifies, and encounters launch failure -> preserves verified file for instant retry
        await aboutVm.DownloadAndInstallUpdateCommand.ExecuteAsync(null);
        launchedPath.Should().NotBeNull();
        File.Exists(launchedPath!).Should().BeTrue();
        aboutVm.HasDownloadedVerifiedInstaller.Should().BeTrue();
        aboutVm.AutoInstallButtonText.Should().Contain("立即安装 v2.0.0");
        aboutVm.UpdateStatusText.Should().Contain("UAC");

        // Second attempt launches immediately and succeeds
        shouldSucceedLaunch = true;
        await aboutVm.DownloadAndInstallUpdateCommand.ExecuteAsync(null);
        aboutVm.UpdateStatusText.Should().Contain("重新启动");
    }

    [Fact]
    public async Task SettingsViewModel_PersistsAutoCheckUpdatesOnStartup_AndSupportsSearch()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("AutoUpdateSettings");
        using var vm = new SettingsViewModel(
            ws.HistoryService,
            SubstituteFactory.CreateLanSyncService(),
            ws.DataTransferService,
            ws.StartupService,
            ws.StoragePaths);

        vm.AutoCheckUpdatesOnStartup.Should().BeTrue();
        vm.HasUnsavedChanges.Should().BeFalse();

        vm.AutoCheckUpdatesOnStartup = false;
        vm.HasUnsavedChanges.Should().BeTrue();

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        ws.HistoryService.CurrentSettings.AutoCheckUpdatesOnStartup.Should().BeFalse();

        vm.SettingsSearchQuery = "自动更新";
        vm.HasSettingsSearchResults.Should().BeTrue();
        vm.SettingsSearchResults.Should().Contain(e => e.Title.Contains("自动检查新版本"));

        var aboutOpened = false;
        vm.RequestOpenAbout += (_, _) => aboutOpened = true;
        vm.OpenAboutAndUpdatesCommand.Execute(null);
        aboutOpened.Should().BeTrue();
    }
}
