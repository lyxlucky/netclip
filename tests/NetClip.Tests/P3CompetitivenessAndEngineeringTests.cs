using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.Updates;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class P3CompetitivenessAndEngineeringTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public P3CompetitivenessAndEngineeringTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipP3Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "p3.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(_repo, _settingsRepo, _imageStorage, _gateway, _foreground);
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
    public void LanPairingCodeHelper_RoundTripsUnicodeAndRejectsTampering()
    {
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        var code = LanPairingCodeHelper.Encode("192.168.1.88", 23443, "研发工作站-Win11", sharedKey);

        Assert.StartsWith("NC2-", code, StringComparison.Ordinal);
        Assert.True(LanPairingCodeHelper.TryDecode(code, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal("192.168.1.88", parsed!.Host);
        Assert.Equal(23443, parsed.Port);
        Assert.Equal("研发工作站-Win11", parsed.DeviceName);
        Assert.Equal(sharedKey, parsed.SharedKey);

        // Tamper one character -> checksum must reject
        var tampered = code[..^1] + (code[^1] == 'A' ? 'B' : 'A');
        Assert.False(LanPairingCodeHelper.TryDecode(tampered, out _));
        Assert.False(LanPairingCodeHelper.TryDecode("INVALID-1234", out _));
    }

    [Fact]
    public async Task LanSyncService_BinaryV2Frame_TransfersImageEndToEndWithoutBase64Bloat()
    {
        var serverDir = Path.Combine(_tempDir, "lan_server");
        Directory.CreateDirectory(serverDir);
        var srvFactory = new SqliteConnectionFactory(Path.Combine(serverDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeers = new SqliteLanPeerRepository(srvFactory);
        var srvImages = new LocalImageStorageService(Path.Combine(serverDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImages, new FakeGateway(), _foreground);
        await srvHistory.InitializeAsync();

        var port = GetFreeTcpPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        await using var server = new LanSyncService(srvPeers, srvHistory, srvImages);
        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);

        await server.StartAsync(port, sharedKey, "Receiver-PC");
        Assert.True(server.IsRunning);

        // Prepare a PNG image entry on client side
        var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8 };
        var savedRelPath = await _imageStorage.SavePngAsync(ContentHashHelper.ComputeImageHash(fakePng), fakePng);
        var entry = new ClipboardEntry
        {
            Id = 1,
            ContentType = ClipboardContentType.Image,
            ImagePath = savedRelPath,
            ImageWidth = 320,
            ImageHeight = 180,
            SourceApp = "SnippingTool"
        };

        var peer = new LanPeer
        {
            Id = 0,
            DeviceName = "Receiver-PC",
            Host = "127.0.0.1",
            Port = port,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.Bidirectional
        };

        var (ok, errCode, errMsg) = await client.SendClipToPeerAsync(peer, entry);
        Assert.True(ok, $"Expected binary v2 NCLB image transfer to succeed, got {errCode}: {errMsg}");

        var received = await srvHistory.QueryAsync(new ClipboardQuery { Limit = 5 });
        var imgEntry = Assert.Single(received);
        Assert.Equal(ClipboardContentType.Image, imgEntry.ContentType);
        Assert.Equal(320, imgEntry.ImageWidth);
        Assert.Equal(180, imgEntry.ImageHeight);
        Assert.True(imgEntry.IsFromLan);
        Assert.NotNull(imgEntry.ImagePath);
        var receivedBytes = await srvImages.ReadPngAsync(imgEntry.ImagePath!);
        Assert.Equal(fakePng, receivedBytes);
    }

    [Fact]
    public void SyntaxTokenizer_TokenizesJsonCodeCliDiff_AndCapsOversizedInput()
    {
        var jsonTokens = SyntaxTokenizer.Tokenize("{\"port\": 23443, \"tls\": true}", SemanticClipKind.Json);
        Assert.Contains(jsonTokens, t => t.Kind == SyntaxTokenKind.JsonKey && t.Text == "\"port\"");
        Assert.Contains(jsonTokens, t => t.Kind == SyntaxTokenKind.Number && t.Text == "23443");
        Assert.Contains(jsonTokens, t => t.Kind == SyntaxTokenKind.Keyword && t.Text == "true");

        var codeTokens = SyntaxTokenizer.Tokenize(" 1  SELECT id FROM entries -- comment", SemanticClipKind.Code);
        Assert.Contains(codeTokens, t => t.Kind == SyntaxTokenKind.LineNumber);
        Assert.Contains(codeTokens, t => t.Kind == SyntaxTokenKind.Keyword && t.Text == "SELECT");
        Assert.Contains(codeTokens, t => t.Kind == SyntaxTokenKind.Comment && t.Text.StartsWith("--", StringComparison.Ordinal));

        var cliTokens = SyntaxTokenizer.Tokenize("dotnet publish --configuration Release", SemanticClipKind.Cli);
        Assert.Contains(cliTokens, t => t.Kind == SyntaxTokenKind.Keyword && t.Text == "dotnet");
        Assert.Contains(cliTokens, t => t.Kind == SyntaxTokenKind.Flag && t.Text == "--configuration");

        var diffTokens = SyntaxTokenizer.Tokenize("--- A\n+++ B\n@@ -1,1 +1,1 @@\n- old\n+ new", SemanticClipKind.Text, isDiffMode: true);
        Assert.Contains(diffTokens, t => t.Kind == SyntaxTokenKind.DiffHeader);
        Assert.Contains(diffTokens, t => t.Kind == SyntaxTokenKind.DiffRemoved);
        Assert.Contains(diffTokens, t => t.Kind == SyntaxTokenKind.DiffAdded);

        // Oversized input > 48 KB returns bounded fallback without scanning all chars
        var huge = new string('x', SyntaxTokenizer.MaxHighlightChars + 2048);
        var bounded = SyntaxTokenizer.Tokenize(huge, SemanticClipKind.Code);
        Assert.Equal(2, bounded.Count);
        Assert.Equal(SyntaxTokenKind.Comment, bounded[1].Kind);
    }

    [Fact]
    public void TemplateExpander_ExpandsAllPlaceholdersAndSpecialPasteTransform()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 5, 22, 30, 45, TimeSpan.FromHours(8));
        var fixedTime = new FixedTimeProvider(fixedNow);
        var fixedGuid = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");

        var template = "Date={{date}} Custom={{date:yyyy/MM/dd}} Time={{time}} UUID={{uuid:N}} Clip={{clipboard}} Rand={{random:10}} Keep={{unknown}}";
        Assert.True(TemplateExpander.HasPlaceholders(template));

        var expanded = TemplateExpander.Expand(template, currentClipboardText: "HELLO", timeProvider: fixedTime, guidFactory: () => fixedGuid);
        Assert.Contains("Date=2026-12-05", expanded);
        Assert.Contains("Custom=2026/12/05", expanded);
        Assert.Contains("Time=22:30:45", expanded);
        Assert.Contains("UUID=112233445566778899aabbccddeeff00", expanded);
        Assert.Contains("Clip=HELLO", expanded);
        Assert.Contains("Keep={{unknown}}", expanded);

        var viaSpecialPaste = SpecialPasteTransformer.Transform(
            "id={{uuid}}",
            SpecialPasteTransform.ExpandTemplate,
            timeProvider: fixedTime,
            guidFactory: () => fixedGuid);
        Assert.Equal("id=11223344-5566-7788-99aa-bbccddeeff00", viaSpecialPaste);
    }

    [Fact]
    public void SequentialPasteQueue_FifoEnqueuePeekDequeueAndClear()
    {
        var q = new SequentialPasteQueue();
        Assert.False(q.IsActive);

        var added = q.EnqueueRange([new QueuedPasteItem(10, "A"), new QueuedPasteItem(20, "B"), new QueuedPasteItem(0, "Ignored")]);
        Assert.Equal(2, added);
        Assert.True(q.IsActive);
        Assert.Equal(2, q.RemainingCount);
        Assert.Equal(10, q.PeekNext()?.EntryId);

        Assert.Equal(10, q.DequeueNext()?.EntryId);
        Assert.Equal(1, q.RemainingCount);
        Assert.Equal(20, q.DequeueNext()?.EntryId);
        Assert.Null(q.DequeueNext());
        Assert.False(q.IsActive);

        q.EnqueueRange([new QueuedPasteItem(30, "C")]);
        q.Clear();
        Assert.Equal(0, q.RemainingCount);
    }

    [Fact]
    public void TextDiffService_ComputesAccurateAddedRemovedUnchangedCounts()
    {
        var identical = TextDiffService.ComputeUnifiedDiff("a\nb", "a\r\nb");
        Assert.True(identical.AreIdentical);
        Assert.Equal(2, identical.UnchangedLines);

        var diff = TextDiffService.ComputeUnifiedDiff("line1\nline2\nline3", "line1\nline2-edited\nline3\nline4");
        Assert.False(diff.AreIdentical);
        Assert.Equal(2, diff.UnchangedLines);
        Assert.Equal(1, diff.RemovedLines);
        Assert.Equal(2, diff.AddedLines);
        Assert.Contains("- line2", diff.UnifiedDiffText);
        Assert.Contains("+ line2-edited", diff.UnifiedDiffText);
        Assert.Contains("+ line4", diff.UnifiedDiffText);
    }

    [Fact]
    public void GitHubUpdateCheckService_ComparesSemVerAndParsesReleaseJson()
    {
        Assert.True(GitHubUpdateCheckService.CompareSemVer("1.2.0", "1.1.9") > 0);
        Assert.True(GitHubUpdateCheckService.CompareSemVer("1.0.0", "1.0.0-rc.1") > 0);
        Assert.Equal(0, GitHubUpdateCheckService.CompareSemVer("v1.0.0", "1.0.0+abc123"));

        var newerJson = """{"tag_name":"v1.3.0","html_url":"https://github.com/lyxlucky/netclip/releases/tag/v1.3.0","body":"Release notes"}""";
        var res = GitHubUpdateCheckService.ParseLatestReleaseJson(newerJson, "1.0.0");
        Assert.True(res.Succeeded);
        Assert.True(res.HasUpdate);
        Assert.Equal("1.3.0", res.LatestVersion);

        var sameJson = """{"tag_name":"v1.0.0","html_url":"https://github.com/lyxlucky/netclip/releases/tag/v1.0.0"}""";
        var same = GitHubUpdateCheckService.ParseLatestReleaseJson(sameJson, "1.0.0");
        Assert.True(same.Succeeded);
        Assert.False(same.HasUpdate);

        var bad = GitHubUpdateCheckService.ParseLatestReleaseJson("{not-json", "1.0.0");
        Assert.False(bad.Succeeded);
    }

    [Fact]
    public async Task FluentViewModels_PairingCode_UpdateCheck_PasteQueue_AndDiff_WorkEndToEnd()
    {
        // 1. LanPeerPairingViewModel pairing code decode
        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var key = LanCryptoHelper.GenerateRandomSharedKey();
        var pairingVm = new LanPeerPairingViewModel(lan, key, 23443);
        pairingVm.PairingCodeInput = LanPairingCodeHelper.Encode("10.0.0.5", 24000, "MacMini-Win", key);
        pairingVm.ApplyPairingCodeCommand.Execute(null);
        Assert.Equal("10.0.0.5", pairingVm.TargetHost);
        Assert.Equal(24000, pairingVm.TargetPort);
        Assert.Equal("MacMini-Win", pairingVm.TargetDeviceName);

        // 2. OnboardingViewModel update check
        var stubUpdate = new StubUpdateCheckService(new UpdateCheckResult(
            Succeeded: true,
            HasUpdate: true,
            CurrentVersion: "1.0.0",
            LatestVersion: "1.4.0",
            ReleaseUrl: "https://example.com/v1.4.0",
            ReleaseNotes: "Notes",
            Message: "发现新版本 v1.4.0"));
        var onboardingVm = new OnboardingViewModel(_historyService, new NoOpStartupRegistrationService(), lan, _dataTransfer, stubUpdate);
        await onboardingVm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("发现新版本 v1.4.0", onboardingVm.UpdateStatusText);
        Assert.Equal("https://example.com/v1.4.0", onboardingVm.LatestReleaseUrl);

        // 3. MainWindowViewModel Fluent queue + diff + template expand
        await _historyService.CreateManualTextClipAsync("alpha\nbeta");
        await _historyService.CreateManualTextClipAsync("alpha\ngamma");
        var mainVm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new NoOpStartupRegistrationService(),
            _tempDir,
            uiPost: a => a())
        {
            IsFluentWindowMode = true
        };
        await mainVm.RefreshAsync();
        Assert.Equal(2, mainVm.Entries.Count);

        mainVm.Entries[0].IsChecked = true;
        mainVm.Entries[1].IsChecked = true;

        // Diff two checked entries
        mainVm.CompareSelectedClipsCommand.Execute(null);
        Assert.True(mainVm.IsInspectorDiffActive);
        Assert.Contains("+ beta", mainVm.InspectorMainCodeText);
        Assert.Contains("- gamma", mainVm.InspectorMainCodeText);

        mainVm.CloseInspectorDiffCommand.Execute(null);
        Assert.False(mainVm.IsInspectorDiffActive);

        // Enqueue and step through Sequential Paste Queue
        mainVm.EnqueueCheckedToPasteQueueCommand.Execute(null);
        Assert.True(mainVm.HasActivePasteQueue);
        Assert.Equal(2, mainVm.PasteQueueRemainingCount);

        await mainVm.PasteNextFromQueueCommand.ExecuteAsync(null);
        Assert.Equal(1, mainVm.PasteQueueRemainingCount);
        Assert.Equal("alpha\ngamma", _gateway.LastWrittenText);

        await mainVm.PasteNextFromQueueCommand.ExecuteAsync(null);
        Assert.Equal(0, mainVm.PasteQueueRemainingCount);
        Assert.Equal("alpha\nbeta", _gateway.LastWrittenText);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("Fixed", now.Offset, "Fixed", "Fixed");
    }

    private sealed class StubUpdateCheckService(UpdateCheckResult result) : IUpdateCheckService
    {
        public string CurrentVersion => result.CurrentVersion;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default) => Task.FromResult(result);
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public string? LastWrittenText { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenText = entry.TextContent;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "TestApp";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class NoOpStartupRegistrationService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }

    private sealed class NoOpGlobalHotkeyService : IGlobalHotkeyService
    {
        public event EventHandler? HotkeyPressed { add { } remove { } }
        public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed { add { } remove { } }
        public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key) => new(true);
        public void Unregister() { }
        public void Dispose() { }
    }
}
