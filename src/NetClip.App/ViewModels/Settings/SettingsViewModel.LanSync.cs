using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 4: LAN Sync & Encryption (Screen 03 + Dedicated Tab + Error State C) ---
    public const string AutoDetectLanHostOption = "自动选择最佳物理网卡";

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
        ? $"共享密钥至少需要 {LanCryptoHelper.MinSharedKeyLength} 位非空白字符（当前 {LanSharedKeyLength} 位），请补全或点击「重新生成」。"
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
        $"当前已配对 {LanPeers.Count} 台信任设备，重新生成并保存后需同步更新对端密钥，确认继续？";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfirmingRemoveLanPeer))]
    [NotifyPropertyChangedFor(nameof(ConfirmingRemoveLanPeerPrompt))]
    private LanPeer? _confirmingRemoveLanPeer;

    public bool HasConfirmingRemoveLanPeer => ConfirmingRemoveLanPeer is not null;
    public string ConfirmingRemoveLanPeerPrompt => ConfirmingRemoveLanPeer is null
        ? string.Empty
        : $"确认移除局域网信任节点「{ConfirmingRemoveLanPeer.DeviceName} ({ConfirmingRemoveLanPeer.Endpoint})」？此操作立即生效且将删除保存的配对密钥。";

    [ObservableProperty] private string _selectedPreferredLanHost = AutoDetectLanHostOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanHealthyBadgeVisible))]
    private bool _isLanListenerRunning;

    [ObservableProperty] private string _lanListenerStatusText = "未启动监听";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyToggleLabel))]
    private bool _isLanSharedKeyVisible;

    public string LanSharedKeyToggleLabel => IsLanSharedKeyVisible ? "隐藏" : "显示";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLanProbingBusy))]
    [NotifyPropertyChangedFor(nameof(ProbeLanPeersButtonLabel))]
    private bool _isLanProbingBusy;

    public bool IsNotLanProbingBusy => !IsLanProbingBusy;
    public string ProbeLanPeersButtonLabel => IsLanProbingBusy ? "探测中..." : "检测在线态";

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
        ? "本地监听端口绑定失败"
        : "无法与对端节点建立加密通道";
    public string LanErrorEndpointPrefix => IsActiveLanErrorPortBind ? "监听地址: " : "对端: ";
    public string LanErrorSecondaryActionLabel => IsActiveLanErrorPortBind ? "切换至随机可用端口" : "核对同步密钥";
    public string LanErrorPrimaryActionLabel => IsActiveLanErrorPortBind ? "重试启动监听" : "立即重试连接";

    public ObservableCollection<LanPeer> LanPeers { get; } = new();
    public ObservableCollection<string> AvailableLanHosts { get; } = new();
    public ObservableCollection<LanSyncTransferLogEntry> RecentLanTransferLogs { get; } = new();
    public bool HasLanPeers => LanPeers.Count > 0;
    public bool HasRecentLanTransferLogs => RecentLanTransferLogs.Count > 0;
    public string LanPeersSummaryText => LanSyncEnabled
        ? $"已启用局域网同步（TCP :{LanSyncPort}）· 已配对 {LanPeers.Count} 台信任设备"
        : $"局域网同步未启用 · 已保存 {LanPeers.Count} 台配对设备";

    partial void OnLanSharedKeyChanged(string value)
    {
        LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(value ?? string.Empty);
    }

    public void SyncLanRuntimeStatus()
    {
        IsLanListenerRunning = _lanSyncService.IsRunning;
        var effectiveHost = ResolveEffectivePairingHost();
        LanListenerStatusText = _lanSyncService.IsRunning
            ? $"监听运行中 · {effectiveHost}:{_lanSyncService.ListenPort} (v3 ECDHE-PSK)"
            : (_lanSyncService.LastError?.ErrorCode == "PORT_BIND_FAILED"
                ? $"端口绑定失败 (:{_lanSyncService.ListenPort})"
                : "未启动监听");
        ActiveLanError = _lanSyncService.LastError;
        OnPropertyChanged(nameof(HasActiveLanError));
        OnPropertyChanged(nameof(IsLanHealthyBadgeVisible));
        OnPropertyChanged(nameof(HasLanPeers));
        OnPropertyChanged(nameof(LanPeersSummaryText));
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
        SetStatus($"已刷新本机局域网网卡列表（共 {Math.Max(0, AvailableLanHosts.Count - 1)} 个可用 IPv4 地址）。", SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private async Task CopyLocalPairingCodeAsync()
    {
        if (string.IsNullOrWhiteSpace(LanSharedKey) || LanSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            SetStatus($"请先生成或填写有效的 AES-256-GCM 共享密钥（至少 {LanCryptoHelper.MinSharedKeyLength} 位）。", SettingsStatusSeverity.Warning);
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
            ? "（注意：当前有未保存的局域网设置变更，请点击「应用」或「保存并关闭」使配对码生效）"
            : string.Empty;
        SetStatus(
            $"已安全复制本机短配对码（{localHost}:{port}，已屏蔽系统云剪贴板历史）{unsavedHint}",
            string.IsNullOrEmpty(unsavedHint) ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Warning);
    }

    private void RefreshAvailableLanHosts()
    {
        var preserved = string.IsNullOrWhiteSpace(SelectedPreferredLanHost)
            ? AutoDetectLanHostOption
            : SelectedPreferredLanHost.Trim();

        var desired = new List<string> { AutoDetectLanHostOption };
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
        SetStatus($"已复制 Windows 防火墙放行命令（TCP :{tcpPort} / UDP :{udpPort}），请以管理员 PowerShell 执行。", SettingsStatusSeverity.Success);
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
            SetStatus($"已切换至可用端口 TCP :{nextPort}，点击「重试启动监听」或「应用」生效。", SettingsStatusSeverity.Info);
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
            SetStatus($"正在与 {peer.DeviceName} ({peer.Endpoint}) 建立加密握手测试...", SettingsStatusSeverity.Info);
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
                SetStatus($"与 {peer.DeviceName} 握手成功（{res.LatencyMs} ms）。", SettingsStatusSeverity.Success);
            }
            else
            {
                SetStatus($"与 {peer.DeviceName} 握手失败（{res.ErrorCode}）：{res.ErrorMessage}", SettingsStatusSeverity.Error);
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
                ? $"已恢复与 {peer.DeviceName} 的局域网同步。"
                : $"已暂停与 {peer.DeviceName} 的局域网同步。",
            SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private async Task ProbeAllLanPeersAsync()
    {
        if (IsLanProbingBusy) return;
        IsLanProbingBusy = true;
        try
        {
            SetStatus("正在检测全部已启用局域网节点在线状态...", SettingsStatusSeverity.Info);
            var online = await _lanSyncService.ProbePeersHealthAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus($"心跳探测完成：{online}/{LanPeers.Count(p => p.IsEnabled)} 台节点在线。", SettingsStatusSeverity.Info);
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
            SetStatus("当前没有可复制的局域网传输记录。", SettingsStatusSeverity.Info);
            return;
        }

        var lines = string.Join(Environment.NewLine, RecentLanTransferLogs.Select(l => l.DisplayLine));
        await _historyService.CopyTransientTextAsync(lines);
        SetStatus($"已复制 {RecentLanTransferLogs.Count} 条局域网传输记录到剪贴板。", SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void ClearLanTransferLogsView()
    {
        RecentLanTransferLogs.Clear();
        OnPropertyChanged(nameof(HasRecentLanTransferLogs));
        SetStatus("已清空当前页面显示的局域网传输记录。", SettingsStatusSeverity.Info);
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
        SetStatus($"已生成新的 AES-256-GCM 共享密钥（指纹 {LanKeyFingerprint}），点击「应用」或「保存并关闭」生效。", SettingsStatusSeverity.Success);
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
        SetStatus($"已移除局域网节点 {peer.DeviceName}。", SettingsStatusSeverity.Info);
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
                    $"无法启动监听：共享密钥至少需要 {LanCryptoHelper.MinSharedKeyLength} 位字符，请先补全或重新生成密钥。",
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
                SetStatus($"局域网监听已在端口 TCP :{_lanSyncService.ListenPort} 成功启动。", SettingsStatusSeverity.Success);
            }
            else
            {
                var errMsg = _lanSyncService.LastError?.ErrorMessage ?? $"端口 {targetPort} 仍无法绑定，请更换端口后重试。";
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
                SetStatus($"与 {peer.DeviceName} 重新握手成功（{res.LatencyMs} ms）。", SettingsStatusSeverity.Success);
            }
            else
            {
                SetStatus(res.ErrorMessage ?? "重试连接失败。", SettingsStatusSeverity.Error);
            }

            await RefreshDynamicMetricsAsync();
        }
        finally
        {
            IsLanProbingBusy = false;
        }
    }
}
