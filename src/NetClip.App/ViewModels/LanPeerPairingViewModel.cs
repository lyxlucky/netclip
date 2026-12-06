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
    private readonly long _editingPeerId;
    private readonly bool _editingIsEnabled;
    private readonly DateTimeOffset _editingCreatedAtUtc;
    private string? _verifiedRemoteDeviceId;

    public event EventHandler<LanPeer>? PeerPaired;
    public event EventHandler? Cancelled;

    public bool IsEditMode => _editingPeerId > 0;
    public string DialogTitleText => IsEditMode
        ? "编辑局域网同步节点 (Ditto Friends)"
        : "配对局域网同步设备 (Ditto Friends)";
    public string PrimaryActionLabel => IsEditMode ? "保存节点修改" : "添加并信任节点";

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

    public LanPeerPairingViewModel(
        ILanSyncService lanSyncService,
        string defaultSharedKey,
        int defaultPort,
        LanPeer? existingPeer = null)
    {
        _lanSyncService = lanSyncService;
        if (existingPeer is not null)
        {
            _editingPeerId = existingPeer.Id;
            _editingIsEnabled = existingPeer.IsEnabled;
            _editingCreatedAtUtc = existingPeer.CreatedAtUtc;
            _verifiedRemoteDeviceId = existingPeer.DeviceId;
            _targetHost = existingPeer.Host;
            _targetPort = existingPeer.Port > 0 ? existingPeer.Port : AppSettings.DefaultLanSyncPort;
            _targetDeviceName = existingPeer.DeviceName;
            _sharedKey = string.IsNullOrWhiteSpace(existingPeer.SharedKey) ? defaultSharedKey : existingPeer.SharedKey;
            _syncDirection = existingPeer.Direction;
            _isHandshakeVerified = existingPeer.IsOnline && string.IsNullOrEmpty(existingPeer.LastErrorCode);
            _verifiedLatencyMs = existingPeer.LatencyMs;
        }
        else
        {
            _editingPeerId = 0;
            _editingIsEnabled = true;
            _editingCreatedAtUtc = DateTimeOffset.UtcNow;
            _sharedKey = defaultSharedKey;
            _targetPort = defaultPort > 0 ? defaultPort : AppSettings.DefaultLanSyncPort;
        }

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

                if (!string.IsNullOrWhiteSpace(result.RemoteDeviceId))
                {
                    _verifiedRemoteDeviceId = result.RemoteDeviceId;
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
            Id = _editingPeerId,
            DeviceName = string.IsNullOrWhiteSpace(TargetDeviceName) ? TargetHost.Trim() : TargetDeviceName.Trim(),
            DeviceId = _verifiedRemoteDeviceId,
            Host = TargetHost.Trim(),
            Port = Math.Clamp(TargetPort, 1, 65535),
            SharedKey = (SharedKey ?? string.Empty).Trim(),
            KeyFingerprint = _lanSyncService.ComputeKeyFingerprint(SharedKey ?? string.Empty),
            Direction = SyncDirection,
            IsEnabled = _editingIsEnabled,
            IsOnline = IsHandshakeVerified,
            LatencyMs = VerifiedLatencyMs,
            LastErrorCode = IsHandshakeVerified ? null : null,
            LastErrorMessage = IsHandshakeVerified ? null : null,
            LastAttemptUtc = DateTimeOffset.UtcNow,
            CreatedAtUtc = _editingCreatedAtUtc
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
