using NetClip.Core.Models;

namespace NetClip.TestKit.Builders;

/// <summary>
/// Fluent builder for LanPeer test objects.
/// </summary>
public sealed class LanPeerBuilder
{
    private LanPeer _peer = new()
    {
        Id = 1,
        DeviceName = "DEV-LAPTOP",
        DeviceId = "peer-device-001",
        Host = "192.168.1.50",
        Port = 23443,
        SharedKey = "StrongPeerSharedSecret-0123456789!",
        KeyFingerprint = "A1B2-C3D4",
        Direction = LanSyncDirection.Bidirectional,
        IsEnabled = true,
        IsOnline = true,
        LatencyMs = 8,
        CreatedAtUtc = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero)
    };

    public static LanPeerBuilder Default() => new();

    public LanPeerBuilder WithId(long id) { _peer = _peer with { Id = id }; return this; }
    public LanPeerBuilder WithName(string name) { _peer = _peer with { DeviceName = name }; return this; }
    public LanPeerBuilder WithEndpoint(string host, int port = 23443) { _peer = _peer with { Host = host, Port = port }; return this; }
    public LanPeerBuilder WithSharedKey(string key, string fingerprint = "F1E2-D3C4") { _peer = _peer with { SharedKey = key, KeyFingerprint = fingerprint }; return this; }
    public LanPeerBuilder WithDirection(LanSyncDirection direction) { _peer = _peer with { Direction = direction }; return this; }
    public LanPeerBuilder Offline(string? errorCode = null, string? errorMessage = null)
    {
        _peer = _peer with { IsOnline = false, LatencyMs = null, LastErrorCode = errorCode, LastErrorMessage = errorMessage };
        return this;
    }
    public LanPeerBuilder Disabled() { _peer = _peer with { IsEnabled = false }; return this; }

    public LanPeer Build() => _peer;
}
