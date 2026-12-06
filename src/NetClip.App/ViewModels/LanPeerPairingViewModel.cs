using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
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

    public string SelectButtonLabel => IsSelected
        ? Loc.T(LKeys.LanPairing_SelectedBtn)
        : Loc.T(LKeys.LanPairing_SelectBtn);

    public DiscoveredPeerItemViewModel(DiscoveredLanPeer model) => Model = model;

    public void RefreshLocalization() => OnPropertyChanged(nameof(SelectButtonLabel));
}

/// <summary>
/// ViewModel for LanPeerPairingDialog (Screen 24/25):
/// Real UDP discovery scan + manual host/port + AES-256-GCM shared key + SHA-256 fingerprint + TCP handshake test.
/// </summary>
public sealed partial class LanPeerPairingViewModel : ObservableObject, IDisposable
{
    private readonly ILanSyncService _lanSyncService;
    private readonly long _editingPeerId;
    private readonly bool _editingIsEnabled;
    private readonly DateTimeOffset _editingCreatedAtUtc;
    private string? _verifiedRemoteDeviceId;
    private int? _lastScanFoundCount;

    public event EventHandler<LanPeer>? PeerPaired;
    public event EventHandler? Cancelled;

    public bool IsEditMode => _editingPeerId > 0;
    public string DialogTitleText => IsEditMode
        ? Loc.T(LKeys.LanPairing_TitleEdit)
        : Loc.T(LKeys.LanPairing_TitleCreate);
    public string PrimaryActionLabel => IsEditMode
        ? Loc.T(LKeys.LanPairing_PrimaryEdit)
        : Loc.T(LKeys.LanPairing_PrimaryCreate);

    public ObservableCollection<DiscoveredPeerItemViewModel> DiscoveredPeers { get; } = new();

    [ObservableProperty] private DiscoveredPeerItemViewModel? _selectedDiscoveredPeer;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanStatusText = Loc.T(LKeys.LanPairing_ScanInitial);
    [ObservableProperty] private string _targetHost = string.Empty;
    [ObservableProperty] private int _targetPort = AppSettings.DefaultLanSyncPort;
    [ObservableProperty] private string _targetDeviceName = string.Empty;
    [ObservableProperty] private string _sharedKey = string.Empty;
    [ObservableProperty] private string _fingerprintStatusText = Loc.T(LKeys.LanPairing_FingerprintHint);
    [ObservableProperty] private bool _isHandshakeVerified;
    [ObservableProperty] private bool _isHandshakeError;
    [ObservableProperty] private bool _isTestingHandshake;
    [ObservableProperty] private string _handshakeFeedback = string.Empty;
    [ObservableProperty] private int? _verifiedLatencyMs;
    [ObservableProperty] private string _pairingCodeInput = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharedKeyToggleLabel))]
    private bool _isSharedKeyVisible;
    public string SharedKeyToggleLabel => IsSharedKeyVisible
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.Settings_Lan_ShowSecret);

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
        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        UiLoc.DispatchToUi(() =>
        {
            OnPropertyChanged(nameof(DialogTitleText));
            OnPropertyChanged(nameof(PrimaryActionLabel));
            OnPropertyChanged(nameof(SharedKeyToggleLabel));
            UpdateFingerprintLabel();
            foreach (var peer in DiscoveredPeers)
            {
                peer.RefreshLocalization();
            }

            if (IsScanning)
            {
                ScanStatusText = Loc.T(LKeys.LanPairing_ScanningUdp);
            }
            else if (_lastScanFoundCount is int foundCount)
            {
                ScanStatusText = foundCount > 0
                    ? Loc.F(LKeys.LanPairing_ScanFound, foundCount)
                    : Loc.T(LKeys.LanPairing_ScanNone);
            }
            else
            {
                ScanStatusText = Loc.T(LKeys.LanPairing_ScanInitial);
            }
        });
    }

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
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
            FingerprintStatusText = Loc.T(LKeys.LanPairing_EnterSharedKey);
            return;
        }

        var fp = _lanSyncService.ComputeKeyFingerprint(SharedKey);
        FingerprintStatusText = IsHandshakeVerified
            ? Loc.F(LKeys.LanPairing_FingerprintMatched, fp)
            : Loc.F(LKeys.LanPairing_FingerprintLocal, fp);
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanStatusText = Loc.T(LKeys.LanPairing_ScanningUdp);
        DiscoveredPeers.Clear();
        try
        {
            var found = await _lanSyncService.DiscoverPeersAsync(TargetPort, TimeSpan.FromMilliseconds(1200));
            foreach (var peer in found)
            {
                DiscoveredPeers.Add(new DiscoveredPeerItemViewModel(peer));
            }

            _lastScanFoundCount = found.Count;
            ScanStatusText = found.Count > 0
                ? Loc.F(LKeys.LanPairing_ScanFound, found.Count)
                : Loc.T(LKeys.LanPairing_ScanNone);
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
        HandshakeFeedback = Loc.T(LKeys.LanPairing_TestingHandshake);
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
                HandshakeFeedback = Loc.F(LKeys.LanPairing_HandshakeSuccess, TargetDeviceName, result.LatencyMs);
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
            HandshakeFeedback = Loc.T(LKeys.LanPairing_HostRequired);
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
            HandshakeFeedback = Loc.T(LKeys.LanPairing_CodeInvalid);
            return;
        }

        TargetHost = parsed.Host;
        TargetPort = parsed.Port;
        TargetDeviceName = parsed.DeviceName;
        SharedKey = parsed.SharedKey;
        IsHandshakeVerified = false;
        IsHandshakeError = false;
        UpdateFingerprintLabel();
        HandshakeFeedback = Loc.F(LKeys.LanPairing_CodeParsed, parsed.DeviceName, parsed.Host, parsed.Port);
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
