using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 4: LAN Sync & Encryption (Screen 03 + Dedicated Tab + Error State C) ---
    public static string AutoDetectLanHostOption => Loc.T(LKeys.Settings_Lan_AutoDetectHost);
    private string _lastAutoDetectLanHostLabel = AutoDetectLanHostOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    [NotifyPropertyChangedFor(nameof(IsLanSharedKeyInvalid))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyValidationError))]
    [NotifyPropertyChangedFor(nameof(IsLanAutoBroadcastSubOptionsEnabled))]
    [NotifyPropertyChangedFor(nameof(LanSubOptionsOpacity))]
    [NotifyPropertyChangedFor(nameof(LanAutoBroadcastSubOptionsOpacity))]
    private bool _lanSyncEnabled;

    public double LanSubOptionsOpacity => LanSyncEnabled ? 1.0 : 0.55;
    public bool IsLanAutoBroadcastSubOptionsEnabled => LanSyncEnabled && LanAutoBroadcastEnabled;
    public double LanAutoBroadcastSubOptionsOpacity => IsLanAutoBroadcastSubOptionsEnabled ? 1.0 : 0.55;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    [NotifyPropertyChangedFor(nameof(LanSyncPortInput))]
    private int _lanSyncPort = AppSettings.DefaultLanSyncPort;

    public decimal? LanSyncPortInput
    {
        get => LanSyncPort;
        set { if (value.HasValue) LanSyncPort = Math.Clamp((int)Math.Round(value.Value), 1024, 65534); }
    }

    [ObservableProperty] private string _lanDeviceName = Environment.MachineName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyLength))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyLengthBadge))]
    [NotifyPropertyChangedFor(nameof(IsLanSharedKeyInvalid))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyValidationError))]
    private string _lanSharedKey = string.Empty;

    public int LanSharedKeyLength => (LanSharedKey ?? string.Empty).Trim().Length;
    public string LanSharedKeyLengthBadge => $"{LanSharedKeyLength} / ≥{LanCryptoHelper.MinSharedKeyLength}";
    public bool IsLanSharedKeyInvalid => LanSyncEnabled && LanSharedKeyLength < LanCryptoHelper.MinSharedKeyLength;
    public string LanSharedKeyValidationError => IsLanSharedKeyInvalid
        ? Loc.F(LKeys.Settings_Lan_SharedKeyTooShort, LanCryptoHelper.MinSharedKeyLength, LanSharedKeyLength)
        : string.Empty;

    [ObservableProperty] private string _lanKeyFingerprint = "UNSET";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanAutoBroadcastSubOptionsEnabled))]
    [NotifyPropertyChangedFor(nameof(LanAutoBroadcastSubOptionsOpacity))]
    private bool _lanAutoBroadcastEnabled = true;

    [ObservableProperty] private bool _lanAutoWriteReceivedToClipboard;
    [ObservableProperty] private bool _lanAutoSyncImages = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanMaxAutoSyncSizeMBInput))]
    private int _lanMaxAutoSyncSizeMB = 10;

    public decimal? LanMaxAutoSyncSizeMBInput
    {
        get => LanMaxAutoSyncSizeMB;
        set { if (value.HasValue) LanMaxAutoSyncSizeMB = Math.Clamp((int)Math.Round(value.Value), 1, 64); }
    }

    [ObservableProperty] private bool _lanRequirePairedPeerWhitelist;
    [ObservableProperty] private bool _lanHeartbeatEnabled = true;
    [ObservableProperty] private bool _isConfirmingRegenerateSharedKey;

    public string ConfirmRegenerateSharedKeyPrompt =>
        Loc.F(LKeys.Settings_Lan_ConfirmRegeneratePrompt, LanPeers.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfirmingRemoveLanPeer))]
    [NotifyPropertyChangedFor(nameof(ConfirmingRemoveLanPeerPrompt))]
    private LanPeer? _confirmingRemoveLanPeer;

    public bool HasConfirmingRemoveLanPeer => ConfirmingRemoveLanPeer is not null;
    public string ConfirmingRemoveLanPeerPrompt => ConfirmingRemoveLanPeer is null
        ? string.Empty
        : Loc.F(LKeys.Settings_Lan_ConfirmRemovePeerPrompt, ConfirmingRemoveLanPeer.DeviceName, ConfirmingRemoveLanPeer.Endpoint);

    [ObservableProperty] private string _selectedPreferredLanHost = AutoDetectLanHostOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanHealthyBadgeVisible))]
    private bool _isLanListenerRunning;

    [ObservableProperty] private string _lanListenerStatusText = Loc.T(LKeys.Settings_Lan_ListenerStopped);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyToggleLabel))]
    private bool _isLanSharedKeyVisible;

    public string LanSharedKeyToggleLabel => IsLanSharedKeyVisible
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.Settings_Lan_ShowSecret);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLanProbingBusy))]
    [NotifyPropertyChangedFor(nameof(ProbeLanPeersButtonLabel))]
    private bool _isLanProbingBusy;

    public bool IsNotLanProbingBusy => !IsLanProbingBusy;
    public string ProbeLanPeersButtonLabel => IsLanProbingBusy
        ? Loc.T(LKeys.Settings_Lan_ProbingBtn)
        : Loc.T(LKeys.Settings_Lan_ProbePeersBtn);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveLanError))]
    [NotifyPropertyChangedFor(nameof(IsLanHealthyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorMessage))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorEndpoint))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorCode))]
    [NotifyPropertyChangedFor(nameof(IsActiveLanErrorPortBind))]
    [NotifyPropertyChangedFor(nameof(LanErrorCardHeadline))]
    [NotifyPropertyChangedFor(nameof(LanErrorEndpointPrefix))]
    [NotifyPropertyChangedFor(nameof(LanErrorSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(LanErrorPrimaryActionLabel))]
    private LanSyncErrorState? _activeLanError;

    public bool HasActiveLanError => ActiveLanError is not null;
    public bool IsLanHealthyBadgeVisible => IsLanListenerRunning && !HasActiveLanError;
    public string ActiveLanErrorMessage => ActiveLanError?.ErrorMessage ?? string.Empty;
    public string ActiveLanErrorEndpoint => ActiveLanError?.Endpoint ?? string.Empty;
    public string ActiveLanErrorCode => ActiveLanError?.ErrorCode ?? string.Empty;
    public bool IsActiveLanErrorPortBind =>
        ActiveLanError is not null &&
        (string.Equals(ActiveLanError.ErrorCode, "PORT_BIND_FAILED", StringComparison.OrdinalIgnoreCase) ||
         ActiveLanError.PeerId == 0);
    public string LanErrorCardHeadline => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.Settings_Lan_ErrHeadlineBind)
        : Loc.T(LKeys.Settings_Lan_ErrHeadlinePeer);
    public string LanErrorEndpointPrefix => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.Settings_Lan_ErrEndpointBindPrefix)
        : Loc.T(LKeys.Settings_Lan_ErrEndpointPeerPrefix);
    public string LanErrorSecondaryActionLabel => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.Settings_Lan_ErrSecActionPort)
        : Loc.T(LKeys.Settings_Lan_ErrSecActionKey);
    public string LanErrorPrimaryActionLabel => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.Settings_Lan_ErrPriActionBind)
        : Loc.T(LKeys.Settings_Lan_ErrPriActionPeer);

    public ObservableCollection<LanPeer> LanPeers { get; } = new();
    public ObservableCollection<string> AvailableLanHosts { get; } = new();
    public ObservableCollection<LanSyncTransferLogEntry> RecentLanTransferLogs { get; } = new();
    public bool HasLanPeers => LanPeers.Count > 0;
    public bool HasRecentLanTransferLogs => RecentLanTransferLogs.Count > 0;
    public string LanPeersSummaryText => LanSyncEnabled
        ? Loc.F(LKeys.Settings_Lan_SummaryEnabled, LanSyncPort, LanPeers.Count)
        : Loc.F(LKeys.Settings_Lan_SummaryDisabled, LanPeers.Count);

    partial void OnLanSharedKeyChanged(string value)
    {
        LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(value ?? string.Empty);
    }

    public void SyncLanRuntimeStatus()
    {
        IsLanListenerRunning = _lanSyncService.IsRunning;
        var effectiveHost = ResolveEffectivePairingHost();
        LanListenerStatusText = _lanSyncService.IsRunning
            ? Loc.F(LKeys.Settings_Lan_ListenerRunningStatus, effectiveHost, _lanSyncService.ListenPort)
            : (_lanSyncService.LastError?.ErrorCode == "PORT_BIND_FAILED"
                ? Loc.F(LKeys.Settings_Lan_ListenerBindFailed, _lanSyncService.ListenPort)
                : Loc.T(LKeys.Settings_Lan_ListenerStopped));
        ActiveLanError = _lanSyncService.LastError;
        OnPropertyChanged(nameof(HasActiveLanError));
        OnPropertyChanged(nameof(IsLanHealthyBadgeVisible));
        OnPropertyChanged(nameof(HasLanPeers));
        OnPropertyChanged(nameof(LanPeersSummaryText));
        OnPropertyChanged(nameof(LanSharedKeyToggleLabel));
        OnPropertyChanged(nameof(LanSharedKeyValidationError));
        OnPropertyChanged(nameof(ProbeLanPeersButtonLabel));
        OnPropertyChanged(nameof(ConfirmRegenerateSharedKeyPrompt));
        OnPropertyChanged(nameof(ConfirmingRemoveLanPeerPrompt));
        OnPropertyChanged(nameof(LanErrorCardHeadline));
        OnPropertyChanged(nameof(LanErrorEndpointPrefix));
        OnPropertyChanged(nameof(LanErrorSecondaryActionLabel));
        OnPropertyChanged(nameof(LanErrorPrimaryActionLabel));
    }

    [RelayCommand]
    private void ToggleLanSharedKeyVisibility() => IsLanSharedKeyVisible = !IsLanSharedKeyVisible;

    public (string SharedKey, int Port, string PreferredHost, bool HasUnsavedLanChanges) GetLanPairingDefaults()
    {
        var port = Math.Clamp(LanSyncPort, 1024, 65534);
        var key = (LanSharedKey ?? string.Empty).Trim();
        var host = ResolveEffectivePairingHost();
        var cur = _historyService.CurrentSettings;
        var hasUnsaved = !LanSyncEnabled ||
                         port != cur.LanSyncPort ||
                         !string.Equals(key, cur.LanSyncSharedKey.Trim(), StringComparison.Ordinal);
        return (key, port, host, hasUnsaved);
    }

    [RelayCommand]
    private void RefreshLanHosts()
    {
        RefreshAvailableLanHosts();
        SyncLanRuntimeStatus();
        SetStatus(Loc.F(LKeys.Settings_Lan_HostsRefreshed, Math.Max(0, AvailableLanHosts.Count - 1)), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private async Task CopyLocalPairingCodeAsync()
    {
        if (string.IsNullOrWhiteSpace(LanSharedKey) || LanSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            SetStatus(Loc.F(LKeys.Settings_Lan_KeyRequiredForPairing, LanCryptoHelper.MinSharedKeyLength), SettingsStatusSeverity.Warning);
            return;
        }

        var localHost = ResolveEffectivePairingHost();
        var deviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim();
        var port = Math.Clamp(LanSyncPort, 1024, 65534);
        var code = LanPairingCodeHelper.Encode(localHost, port, deviceName, LanSharedKey.Trim());
        await _historyService.CopySensitiveTransientTextAsync(code);
        var unsavedHint = !LanSyncEnabled ||
                          !string.Equals(LanSharedKey.Trim(), _historyService.CurrentSettings.LanSyncSharedKey.Trim(), StringComparison.Ordinal) ||
                          port != _historyService.CurrentSettings.LanSyncPort
            ? Loc.T(LKeys.Settings_Lan_PairingUnsavedSuffix)
            : string.Empty;
        SetStatus(
            Loc.F(LKeys.Settings_Lan_PairingCodeCopied, localHost, port, unsavedHint),
            string.IsNullOrEmpty(unsavedHint) ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Warning);
    }

    private void RefreshAvailableLanHosts()
    {
        var currentAutoLabel = AutoDetectLanHostOption;
        var wasAuto = string.IsNullOrWhiteSpace(SelectedPreferredLanHost) ||
                      string.Equals(SelectedPreferredLanHost, _lastAutoDetectLanHostLabel, StringComparison.Ordinal) ||
                      string.Equals(SelectedPreferredLanHost, currentAutoLabel, StringComparison.Ordinal);
        _lastAutoDetectLanHostLabel = currentAutoLabel;

        var preserved = wasAuto
            ? currentAutoLabel
            : SelectedPreferredLanHost.Trim();

        var desired = new List<string> { currentAutoLabel };
        try
        {
            foreach (var c in LanNetworkHelper.EnumerateActiveIpv4Candidates())
            {
                if (!LanNetworkHelper.IsApipa(c.Address))
                {
                    var ip = c.Address.ToString();
                    if (!desired.Contains(ip, StringComparer.Ordinal))
                    {
                        desired.Add(ip);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsViewModel>().ViewModelOperationFailed(ex, nameof(SettingsViewModel), "RefreshAvailableLanHosts");
        }

        if (!desired.Contains(preserved, StringComparer.Ordinal))
        {
            desired.Add(preserved);
        }

        var prevSuppress = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            // Avoid resetting AvailableLanHosts when unchanged so Avalonia ComboBox never clears SelectedItem unnecessarily
            if (AvailableLanHosts.Count != desired.Count || !AvailableLanHosts.SequenceEqual(desired, StringComparer.Ordinal))
            {
                AvailableLanHosts.Clear();
                foreach (var host in desired)
                {
                    AvailableLanHosts.Add(host);
                }
            }

            if (!string.Equals(SelectedPreferredLanHost, preserved, StringComparison.Ordinal))
            {
                SelectedPreferredLanHost = preserved;
            }
        }
        finally
        {
            _suppressDirtyTracking = prevSuppress;
        }
    }

    private string ResolveEffectivePairingHost()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPreferredLanHost) &&
            !string.Equals(SelectedPreferredLanHost, AutoDetectLanHostOption, StringComparison.Ordinal))
        {
            return SelectedPreferredLanHost.Trim();
        }

        return LanNetworkHelper.ResolvePreferredLanHost();
    }

    [RelayCommand]
    private async Task CopyFirewallRuleCommandAsync()
    {
        var tcpPort = Math.Clamp(LanSyncPort, 1024, 65534);
        var udpPort = tcpPort + 1;
        var script =
            $"netsh advfirewall firewall add rule name=\"NetClip LAN Sync TCP {tcpPort}\" dir=in action=allow protocol=TCP localport={tcpPort} profile=private" +
            Environment.NewLine +
            $"netsh advfirewall firewall add rule name=\"NetClip LAN Discovery UDP {udpPort}\" dir=in action=allow protocol=UDP localport={udpPort} profile=private";
        await _historyService.CopyTransientTextAsync(script);
        SetStatus(Loc.F(LKeys.Settings_Lan_FirewallCopied, tcpPort, udpPort), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void EditLanPeer(LanPeer? peer)
    {
        if (peer is null) return;
        RequestEditLanPeer?.Invoke(this, peer);
    }

    [RelayCommand]
    private void EditActiveErrorLanPeer()
    {
        if (IsActiveLanErrorPortBind)
        {
            var nextPort = FindAvailableLanPort(LanSyncPort);
            LanSyncPort = nextPort;
            SetStatus(Loc.F(LKeys.Settings_Lan_SwitchedFreePort, nextPort), SettingsStatusSeverity.Info);
            return;
        }

        if (ActiveLanError is not null)
        {
            var peer = LanPeers.FirstOrDefault(p =>
                p.Id == ActiveLanError.PeerId ||
                string.Equals(p.Endpoint, ActiveLanError.Endpoint, StringComparison.OrdinalIgnoreCase));
            if (peer is not null)
            {
                RequestEditLanPeer?.Invoke(this, peer);
                return;
            }
        }

        RequestOpenLanPairing?.Invoke(this, EventArgs.Empty);
    }

    private static int FindAvailableLanPort(int currentPort)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var candidate = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                if (candidate is >= 1024 and <= 65534 && candidate != currentPort)
                {
                    return candidate;
                }
            }
            catch
            {
                break;
            }
        }

        return currentPort is >= 1024 and < 65530 ? currentPort + 2 : AppSettings.DefaultLanSyncPort + 10;
    }

    [RelayCommand]
    private async Task TestLanPeerAsync(LanPeer? peer)
    {
        if (peer is null || IsLanProbingBusy) return;
        IsLanProbingBusy = true;
        try
        {
            var key = string.IsNullOrWhiteSpace(peer.SharedKey) ? LanSharedKey : peer.SharedKey;
            SetStatus(Loc.F(LKeys.Settings_Lan_TestingHandshake, peer.DeviceName, peer.Endpoint), SettingsStatusSeverity.Info);
            var res = await _lanSyncService.TestHandshakeAsync(peer.Host, peer.Port, key);
            if (res.Success)
            {
                await _lanSyncService.AddOrUpdatePeerAsync(peer with
                {
                    DeviceName = string.IsNullOrWhiteSpace(res.RemoteDeviceName) ? peer.DeviceName : res.RemoteDeviceName,
                    DeviceId = string.IsNullOrWhiteSpace(res.RemoteDeviceId) ? peer.DeviceId : res.RemoteDeviceId,
                    IsOnline = true,
                    LatencyMs = res.LatencyMs,
                    LastErrorCode = null,
                    LastErrorMessage = null,
                    LastAttemptUtc = DateTimeOffset.UtcNow
                });
                SetStatus(Loc.F(LKeys.Settings_Lan_HandshakeSuccess, peer.DeviceName, res.LatencyMs), SettingsStatusSeverity.Success);
            }
            else
            {
                SetStatus(Loc.F(LKeys.Settings_Lan_HandshakeFailed, peer.DeviceName, res.ErrorCode ?? string.Empty, res.ErrorMessage ?? string.Empty), SettingsStatusSeverity.Error);
            }

            await RefreshDynamicMetricsAsync();
        }
        finally
        {
            IsLanProbingBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleLanPeerEnabledAsync(LanPeer? peer)
    {
        if (peer is null) return;
        var next = !peer.IsEnabled;
        await _lanSyncService.AddOrUpdatePeerAsync(peer with { IsEnabled = next });
        await RefreshDynamicMetricsAsync();
        SetStatus(
            next
                ? Loc.F(LKeys.Settings_Lan_PeerResumed, peer.DeviceName)
                : Loc.F(LKeys.Settings_Lan_PeerPaused, peer.DeviceName),
            SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private async Task ProbeAllLanPeersAsync()
    {
        if (IsLanProbingBusy) return;
        IsLanProbingBusy = true;
        try
        {
            SetStatus(Loc.T(LKeys.Settings_Lan_ProbingAllPeers), SettingsStatusSeverity.Info);
            var online = await _lanSyncService.ProbePeersHealthAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus(Loc.F(LKeys.Settings_Lan_ProbeAllDone, online, LanPeers.Count(p => p.IsEnabled)), SettingsStatusSeverity.Info);
        }
        finally
        {
            IsLanProbingBusy = false;
        }
    }

    [RelayCommand]
    private async Task CopyLanTransferLogsAsync()
    {
        if (RecentLanTransferLogs.Count == 0)
        {
            SetStatus(Loc.T(LKeys.Settings_Lan_NoLogsToCopy), SettingsStatusSeverity.Info);
            return;
        }

        var lines = string.Join(Environment.NewLine, RecentLanTransferLogs.Select(l => l.DisplayLine));
        await _historyService.CopyTransientTextAsync(lines);
        SetStatus(Loc.F(LKeys.Settings_Lan_LogsCopied, RecentLanTransferLogs.Count), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void ClearLanTransferLogsView()
    {
        RecentLanTransferLogs.Clear();
        OnPropertyChanged(nameof(HasRecentLanTransferLogs));
        SetStatus(Loc.T(LKeys.Settings_Lan_LogsCleared), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void BeginRegenerateSharedKey()
    {
        if (LanPeers.Count > 0)
        {
            OnPropertyChanged(nameof(ConfirmRegenerateSharedKeyPrompt));
            IsConfirmingRegenerateSharedKey = true;
            SetStatus(ConfirmRegenerateSharedKeyPrompt, SettingsStatusSeverity.Warning);
            return;
        }

        RegenerateSharedKey();
    }

    [RelayCommand]
    private void CancelRegenerateSharedKey()
    {
        IsConfirmingRegenerateSharedKey = false;
        if (StatusSeverity == SettingsStatusSeverity.Warning)
        {
            SetStatus(string.Empty, SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private void ConfirmRegenerateSharedKey()
    {
        IsConfirmingRegenerateSharedKey = false;
        RegenerateSharedKey();
    }

    [RelayCommand]
    private void RegenerateSharedKey()
    {
        IsConfirmingRegenerateSharedKey = false;
        LanSharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        SetStatus(Loc.F(LKeys.Settings_Lan_KeyRegenerated, LanKeyFingerprint), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void OpenLanPairingDialog()
    {
        RequestOpenLanPairing?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void BeginRemoveLanPeer(LanPeer? peer)
    {
        if (peer is null) return;
        ConfirmingRemoveLanPeer = peer;
    }

    [RelayCommand]
    private void CancelRemoveLanPeer()
    {
        ConfirmingRemoveLanPeer = null;
    }

    [RelayCommand]
    private async Task ConfirmRemoveLanPeerAsync()
    {
        var peer = ConfirmingRemoveLanPeer;
        ConfirmingRemoveLanPeer = null;
        if (peer is not null)
        {
            await RemoveLanPeerAsync(peer);
        }
    }

    [RelayCommand]
    private async Task RemoveLanPeerAsync(LanPeer? peer)
    {
        if (peer is null) return;
        if (ConfirmingRemoveLanPeer?.Id == peer.Id)
        {
            ConfirmingRemoveLanPeer = null;
        }

        await _lanSyncService.RemovePeerAsync(peer.Id);
        await RefreshDynamicMetricsAsync();
        SetStatus(Loc.F(LKeys.Settings_Lan_PeerRemoved, peer.DeviceName), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private async Task RetryLanPeerConnectionAsync()
    {
        if (ActiveLanError is null) return;

        if (IsActiveLanErrorPortBind)
        {
            var trimmedKey = (LanSharedKey ?? string.Empty).Trim();
            if (trimmedKey.Length < LanCryptoHelper.MinSharedKeyLength)
            {
                SetStatus(
                    Loc.F(LKeys.Settings_Lan_RetryKeyTooShort, LanCryptoHelper.MinSharedKeyLength),
                    SettingsStatusSeverity.Error);
                return;
            }

            var targetPort = Math.Clamp(LanSyncPort, 1024, 65534);
            var deviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim();
            await _lanSyncService.StartAsync(targetPort, trimmedKey, deviceName);
            SyncLanRuntimeStatus();

            if (_lanSyncService.IsRunning)
            {
                var updated = BuildSettingsDraft();
                await _historyService.UpdateSettingsAsync(updated);
                _draftBaseSettings = _historyService.CurrentSettings;
                _savedSnapshot = BuildSettingsDraft();
                HasUnsavedChanges = false;
                SettingsApplied?.Invoke(this, updated);
                SetStatus(Loc.F(LKeys.Settings_Lan_ListenerStarted, _lanSyncService.ListenPort), SettingsStatusSeverity.Success);
            }
            else
            {
                var errMsg = _lanSyncService.LastError?.ErrorMessage ?? Loc.F(LKeys.Settings_Lan_RetryPortStillFailed, targetPort);
                SetStatus(errMsg, SettingsStatusSeverity.Error);
            }

            return;
        }

        if (IsLanProbingBusy) return;
        var peer = LanPeers.FirstOrDefault(p => p.Id == ActiveLanError.PeerId);
        if (peer is null) return;

        IsLanProbingBusy = true;
        try
        {
            var res = await _lanSyncService.TestHandshakeAsync(peer.Host, peer.Port, string.IsNullOrWhiteSpace(peer.SharedKey) ? LanSharedKey : peer.SharedKey);
            if (res.Success)
            {
                await _lanSyncService.AddOrUpdatePeerAsync(peer with
                {
                    IsOnline = true,
                    LatencyMs = res.LatencyMs,
                    LastErrorCode = null,
                    LastErrorMessage = null,
                    LastAttemptUtc = DateTimeOffset.UtcNow
                });
                SetStatus(Loc.F(LKeys.Settings_Lan_RehandshakeSuccess, peer.DeviceName, res.LatencyMs), SettingsStatusSeverity.Success);
            }
            else
            {
                SetStatus(res.ErrorMessage ?? Loc.T(LKeys.Settings_Lan_RetryFailedFallback), SettingsStatusSeverity.Error);
            }

            await RefreshDynamicMetricsAsync();
        }
        finally
        {
            IsLanProbingBusy = false;
        }
    }
}
