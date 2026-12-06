using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace NetClip.Tests.Snapshots;

[Trait(TestCategories.Key, TestCategories.Snapshot)]
public sealed class StructuredOutputSnapshotTests
{
    [Fact]
    public Task SyntaxTokenizer_CSharpAndJsonSample_MatchesSnapshot()
    {
        const string sample = """
            public async Task<int> CountAsync(string filter)
            {
                // count active entries
                return filter == "all" ? 42 : 0;
            }
            """;

        var tokens = SyntaxTokenizer.Tokenize(sample, SemanticClipKind.Code);
        var formatted = tokens.Select(t => $"{t.Kind}:{t.Text.Replace("\r\n", "\\n").Replace("\n", "\\n")}").ToList();
        return Verify(formatted);
    }

    [Fact]
    public Task TextDiffService_UnifiedDiff_MatchesSnapshot()
    {
        const string left = "line-1\nold-line-2\nline-3\nremoved-line-4";
        const string right = "line-1\nnew-line-2\nline-3\nadded-line-5";

        var result = TextDiffService.ComputeUnifiedDiff(left, right, "Clip#1", "Clip#2");
        return Verify(new
        {
            result.AddedLines,
            result.RemovedLines,
            result.UnchangedLines,
            result.SummaryLabel,
            result.WasTruncated,
            UnifiedDiffText = result.UnifiedDiffText.Replace("\r\n", "\n")
        });
    }

    [Fact]
    public Task SensitiveDataRedactionPolicy_DestructuredSchemas_MatchSnapshot()
    {
        var sink = new ListSink();
        using var logger = new LoggerConfiguration()
            .Destructure.With<SensitiveDataRedactionPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var entry = ClipboardEntryBuilder.Text("SECRET_TEXT_SHOULD_NEVER_APPEAR")
            .WithId(42)
            .WithHash("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")
            .WithSourceApp("Code.exe")
            .Pinned()
            .Build();

        var settings = AppSettingsBuilder.Default()
            .WithLanSync(true, "SECRET_PSK_SHOULD_NEVER_APPEAR", 23443)
            .WithIgnoredApps("1Password.exe", "Bitwarden.exe")
            .Build();

        var peer = LanPeerBuilder.Default()
            .WithId(7)
            .WithName("WORKSTATION")
            .WithEndpoint("192.168.1.20", 23443)
            .WithSharedKey("SECRET_PEER_KEY", "1122-3344")
            .Build();

        logger.Information("Snapshot {@Entry} {@Settings} {@Peer}", entry, settings, peer);

        var snapshot = sink.Events[0].Properties.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.ToString());

        return Verify(snapshot);
    }

    [Fact]
    public async Task DataTransferService_ExportSettingsJson_RedactsSecretAndMatchesSnapshot()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsSnapshot");
        var settings = AppSettingsBuilder.Default()
            .WithTheme(AppThemeMode.Dark, WindowBackdropMaterial.Mica)
            .WithTypography("Inter", "Cascadia Mono", listFontSize: 16, monoFontSize: 15, summaryMaxLines: 2)
            .WithLanSync(enabled: true, sharedKey: "SUPER_SECRET_PSK_MUST_BE_STRIPPED", port: 23443)
            .WithUrlPreview(UrlPreviewFetchMode.Manual, "mail.google.com", "*.corp.local")
            .WithIgnoredApps("1Password.exe", "KeePassXC.exe")
            .Build() with
        {
            BaiduOcrApiKey = "SUPER_SECRET_BAIDU_AK",
            BaiduOcrSecretKey = "SUPER_SECRET_BAIDU_SK",
            TencentOcrSecretId = "SUPER_SECRET_TENCENT_ID",
            TencentOcrSecretKey = "SUPER_SECRET_TENCENT_SK",
            AliyunOcrAccessKeyId = "SUPER_SECRET_ALIYUN_AK",
            AliyunOcrAccessKeySecret = "SUPER_SECRET_ALIYUN_SK"
        };

        var exportPath = Path.Combine(ws.TempDirectory, "settings_export.json");
        await ws.DataTransferService.ExportSettingsJsonAsync(settings, exportPath);
        var json = await File.ReadAllTextAsync(exportPath);

        await VerifyJson(json);
    }

    private sealed class ListSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
