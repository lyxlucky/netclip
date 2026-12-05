using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class DiscoveredPeerItemViewModel : ObservableObject
{
    public DiscoveredLanPeer Model { get; }
    public string DeviceName => Model.DeviceName;
    public string Host => Model.Host;
    public int Port => Model.Port;
    public string OsVersion => Model.OsVersion;
    public string AppVersion => Model.AppVersion;
    public int LatencyMs => Model.LatencyMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectButtonLabel))]
    private bool _isSelected;

    public string SelectButtonLabel => IsSelected ? "已选中" : "选择";

    public DiscoveredPeerItemViewModel(DiscoveredLanPeer model) => Model = model;
}

/// <summary>
/// ViewModel for LanPeerPairingDialog (Screen 24/25):
/// Real UDP discovery scan + manual host/port + AES-256-GCM shared key + SHA-256 fingerprint + TCP handshake test.
/// </summary>
public sealed partial class LanPeerPairingViewModel : ObservableObject
{
    private readonly ILanSyncService _lanSyncService;

    public event EventHandler<LanPeer>? PeerPaired;
    public event EventHandler? Cancelled;

    public ObservableCollection<DiscoveredPeerItemViewModel> DiscoveredPeers { get; } = new();

    [ObservableProperty] private DiscoveredPeerItemViewModel? _selectedDiscoveredPeer;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanStatusText = "正在扫描局域网节点...";
    [ObservableProperty] private string _targetHost = string.Empty;
    [ObservableProperty] private int _targetPort = AppSettings.DefaultLanSyncPort;
    [ObservableProperty] private string _targetDeviceName = string.Empty;
    [ObservableProperty] private string _sharedKey = string.Empty;
    [ObservableProperty] private string _fingerprintStatusText = "输入共享密钥后自动计算 SHA-256 指纹";
    [ObservableProperty] private bool _isHandshakeVerified;
    [ObservableProperty] private bool _isHandshakeError;
    [ObservableProperty] private bool _isTestingHandshake;
    [ObservableProperty] private string _handshakeFeedback = string.Empty;
    [ObservableProperty] private int? _verifiedLatencyMs;
    [ObservableProperty] private string _pairingCodeInput = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharedKeyToggleLabel))]
    private bool _isSharedKeyVisible;
    public string SharedKeyToggleLabel => IsSharedKeyVisible ? "隐藏" : "显示";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBidirectional))]
    [NotifyPropertyChangedFor(nameof(IsSendOnly))]
    [NotifyPropertyChangedFor(nameof(IsReceiveOnly))]
    private LanSyncDirection _syncDirection = LanSyncDirection.Bidirectional;

    public bool IsBidirectional => SyncDirection == LanSyncDirection.Bidirectional;
    public bool IsSendOnly => SyncDirection == LanSyncDirection.SendOnly;
    public bool IsReceiveOnly => SyncDirection == LanSyncDirection.ReceiveOnly;

    public LanPeerPairingViewModel(ILanSyncService lanSyncService, string defaultSharedKey, int defaultPort)
    {
        _lanSyncService = lanSyncService;
        _sharedKey = defaultSharedKey;
        _targetPort = defaultPort > 0 ? defaultPort : AppSettings.DefaultLanSyncPort;
        UpdateFingerprintLabel();
    }

    partial void OnSharedKeyChanged(string value)
    {
        IsHandshakeVerified = false;
        UpdateFingerprintLabel();
    }

    private void UpdateFingerprintLabel()
    {
        if (string.IsNullOrWhiteSpace(SharedKey))
        {
            FingerprintStatusText = "请输入 AES-256-GCM 共享配对密钥";
            return;
        }

        var fp = _lanSyncService.ComputeKeyFingerprint(SharedKey);
        FingerprintStatusText = IsHandshakeVerified
            ? $"SHA-256 指纹已匹配 ({fp})"
            : $"本地指纹: {fp}";
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanStatusText = "正在通过 UDP 广播扫描局域网在线节点...";
        DiscoveredPeers.Clear();
        try
        {
            var found = await _lanSyncService.DiscoverPeersAsync(TargetPort, TimeSpan.FromMilliseconds(1200));
            foreach (var peer in found)
            {
                DiscoveredPeers.Add(new DiscoveredPeerItemViewModel(peer));
            }

            ScanStatusText = found.Count > 0
                ? $"发现 {found.Count} 台局域网在线设备"
                : "未扫描到广播响应（可直接在下方手动输入目标主机 IP）";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private void SelectDiscoveredPeer(DiscoveredPeerItemViewModel? peer)
    {
        if (peer is null) return;
        foreach (var item in DiscoveredPeers)
        {
            item.IsSelected = ReferenceEquals(item, peer);
        }

        SelectedDiscoveredPeer = peer;
        TargetHost = peer.Host;
        TargetPort = peer.Port;
        TargetDeviceName = peer.DeviceName;
        VerifiedLatencyMs = peer.LatencyMs;
    }

    [RelayCommand]
    private void SetDirection(string dir)
    {
        SyncDirection = dir switch
        {
            "send" => LanSyncDirection.SendOnly,
            "receive" => LanSyncDirection.ReceiveOnly,
            _ => LanSyncDirection.Bidirectional
        };
    }

    [RelayCommand]
    private void ToggleSharedKeyVisibility() => IsSharedKeyVisible = !IsSharedKeyVisible;

    [RelayCommand]
    private async Task TestHandshakeAsync()
    {
        if (IsTestingHandshake) return;
        IsTestingHandshake = true;
        IsHandshakeError = false;
        HandshakeFeedback = "正在建立 AES-256-GCM 加密握手...";
        try
        {
            var result = await _lanSyncService.TestHandshakeAsync(TargetHost, TargetPort, SharedKey);
            if (result.Success)
            {
                IsHandshakeVerified = true;
                IsHandshakeError = false;
                VerifiedLatencyMs = result.LatencyMs;
                if (!string.IsNullOrWhiteSpace(result.RemoteDeviceName))
                {
                    TargetDeviceName = result.RemoteDeviceName;
                }

                UpdateFingerprintLabel();
                HandshakeFeedback = $"握手成功 · 对端 {TargetDeviceName} · 延迟 {result.LatencyMs} ms";
            }
            else
            {
                IsHandshakeVerified = false;
                IsHandshakeError = true;
                UpdateFingerprintLabel();
                HandshakeFeedback = $"{result.ErrorCode}: {result.ErrorMessage}";
            }
        }
        finally
        {
            IsTestingHandshake = false;
        }
    }

    [RelayCommand]
    private async Task AddAndTrustPeerAsync()
    {
        if (string.IsNullOrWhiteSpace(TargetHost))
        {
            IsHandshakeError = true;
            HandshakeFeedback = "请输入目标主机 IP 或计算机名";
            return;
        }

        var peer = new LanPeer
        {
            DeviceName = string.IsNullOrWhiteSpace(TargetDeviceName) ? TargetHost.Trim() : TargetDeviceName.Trim(),
            Host = TargetHost.Trim(),
            Port = Math.Clamp(TargetPort, 1, 65535),
            SharedKey = SharedKey,
            KeyFingerprint = _lanSyncService.ComputeKeyFingerprint(SharedKey),
            Direction = SyncDirection,
            IsOnline = IsHandshakeVerified,
            LatencyMs = VerifiedLatencyMs,
            LastAttemptUtc = DateTimeOffset.UtcNow,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        var saved = await _lanSyncService.AddOrUpdatePeerAsync(peer);
        PeerPaired?.Invoke(this, saved);
    }

    [RelayCommand]
    private void ApplyPairingCode()
    {
        if (!LanPairingCodeHelper.TryDecode(PairingCodeInput, out var parsed) || parsed is null)
        {
            IsHandshakeError = true;
            HandshakeFeedback = "配对码格式无效或校验失败（应以 NC2- 开头）。";
            return;
        }

        TargetHost = parsed.Host;
        TargetPort = parsed.Port;
        TargetDeviceName = parsed.DeviceName;
        SharedKey = parsed.SharedKey;
        IsHandshakeVerified = false;
        IsHandshakeError = false;
        UpdateFingerprintLabel();
        HandshakeFeedback = $"已解析配对码：{parsed.DeviceName} ({parsed.Host}:{parsed.Port})，请点击「测试握手」验证连接。";
    }

    public string BuildLocalPairingCode(string localHost)
    {
        return LanPairingCodeHelper.Encode(
            string.IsNullOrWhiteSpace(localHost) ? Environment.MachineName : localHost,
            _lanSyncService.ListenPort > 0 ? _lanSyncService.ListenPort : TargetPort,
            _lanSyncService.LocalDeviceName,
            SharedKey);
    }

    [RelayCommand]
    private void Cancel() => Cancelled?.Invoke(this, EventArgs.Empty);
}
