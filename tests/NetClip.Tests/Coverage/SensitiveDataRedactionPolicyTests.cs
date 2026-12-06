using System.Text;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class SensitiveDataRedactionPolicyTests
{
    private const string SecretClipText = "TOP_SECRET_CLIPBOARD_BODY_991188";
    private const string SecretSharedKey = "SUPER_SECRET_LAN_PSK_2026_NEVER_LOG";
    private const string SecretFilePath = @"C:\Users\SecretUser\PrivateVault\passwords.kdbx";

    [Fact]
    public void SerilogDestructuring_NeverLeaksPlaintextOrSecrets_ForAllSensitiveDomainModels()
    {
        var sink = new CapturingSink();
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Destructure.With<SensitiveDataRedactionPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var entry = ClipboardEntryBuilder.Text(SecretClipText)
            .WithId(77)
            .WithSourceApp("Code.exe")
            .Pinned()
            .Build();

        var payload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            TextContent = SecretClipText,
            FilePaths = [SecretFilePath],
            ImagePngBytes = Encoding.UTF8.GetBytes("PNG_SECRET_PAYLOAD"),
            SourceApp = "Explorer.exe"
        };

        var settings = AppSettingsBuilder.Default()
            .WithLanSync(enabled: true, sharedKey: SecretSharedKey, port: 24567)
            .WithIgnoredApps("1Password.exe", "KeePassXC.exe")
            .Build();

        var peer = LanPeerBuilder.Default()
            .WithName("OFFICE-PC")
            .WithSharedKey(SecretSharedKey, "AA11-BB22")
            .Build();

        logger.Information("Entry={@Entry} Payload={@Payload} Settings={@Settings} Peer={@Peer}",
            entry, payload, settings, peer);

        sink.Events.Should().ContainSingle();
        var rendered = sink.Events[0].RenderMessage();

        // Hard Never-Log assertions
        rendered.Should().NotContain(SecretClipText);
        rendered.Should().NotContain(SecretSharedKey);
        rendered.Should().NotContain(SecretFilePath);
        rendered.Should().NotContain("PrivateVault");
        rendered.Should().NotContain("PNG_SECRET_PAYLOAD");

        // Safe diagnostic metadata MUST still be preserved
        var props = sink.Events[0].Properties;
        var entryStruct = props["Entry"].Should().BeOfType<StructureValue>().Subject;
        entryStruct.Properties.Should().Contain(p => p.Name == "Id" && Equals(((ScalarValue)p.Value).Value, 77L));
        entryStruct.Properties.Should().Contain(p => p.Name == "Hash8");
        entryStruct.Properties.Should().NotContain(p => p.Name == nameof(ClipboardEntry.TextContent));
        entryStruct.Properties.Should().NotContain(p => p.Name == nameof(ClipboardEntry.PreviewText));

        var settingsStruct = props["Settings"].Should().BeOfType<StructureValue>().Subject;
        settingsStruct.Properties.Should().Contain(p => p.Name == "HasLanSharedKey" && Equals(((ScalarValue)p.Value).Value, true));
        settingsStruct.Properties.Should().NotContain(p => p.Name == nameof(AppSettings.LanSyncSharedKey));

        var peerStruct = props["Peer"].Should().BeOfType<StructureValue>().Subject;
        peerStruct.Properties.Should().Contain(p => p.Name == "KeyFingerprint");
        peerStruct.Properties.Should().NotContain(p => p.Name == nameof(LanPeer.SharedKey));
    }

    [Fact]
    public void TryDestructure_ReturnsFalse_ForUnrelatedTypes()
    {
        var policy = new SensitiveDataRedactionPolicy();
        var handled = policy.TryDestructure("ordinary-string", new DummyFactory(), out var result);
        handled.Should().BeFalse();
        result.Should().BeNull();
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private sealed class DummyFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false)
            => new ScalarValue(value);
    }
}
