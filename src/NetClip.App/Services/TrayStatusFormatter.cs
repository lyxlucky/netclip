using NetClip.Core.Models;

namespace NetClip.App.Services;

public enum TrayIconVisualState
{
    Listening = 0,
    Paused = 1,
    Warning = 2
}

/// <summary>
/// Pure formatter for tray multi-line tooltips, timed DND countdown labels, and visual icon states.
/// </summary>
public static class TrayStatusFormatter
{
    public static TrayIconVisualState ResolveIconState(
        bool isActivelyListening,
        int activeHotkeyConflictCount,
        bool hasLanSyncError)
    {
        if (!isActivelyListening)
        {
            return TrayIconVisualState.Paused;
        }

        if (activeHotkeyConflictCount > 0 || hasLanSyncError)
        {
            return TrayIconVisualState.Warning;
        }

        return TrayIconVisualState.Listening;
    }

    public static string FormatRemainingCountdown(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return "00:00";
        }

        var totalSeconds = (int)Math.Ceiling(remaining.TotalSeconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;
        return hours > 0
            ? $"{hours:D2}:{minutes:D2}:{seconds:D2}"
            : $"{minutes:D2}:{seconds:D2}";
    }

    public static string BuildTrayToolTip(
        AppSettings settings,
        bool isActivelyListening,
        bool isTemporarilyPaused,
        DateTimeOffset? pausedUntilUtc,
        DateTimeOffset nowUtc,
        int todayCount,
        int totalCount,
        bool isLanSyncActive,
        int onlineLanPeerCount,
        int activeHotkeyConflictCount,
        bool hasLanSyncError)
    {
        var lines = new List<string>(3);

        if (isActivelyListening)
        {
            var hk = settings.FormatHotkeyDisplay();
            lines.Add(hk == "未绑定"
                ? "NetClip · 监听中"
                : $"NetClip · 监听中 ({hk})");
        }
        else if (isTemporarilyPaused && pausedUntilUtc.HasValue)
        {
            var remainingMin = Math.Max(1, (int)Math.Ceiling((pausedUntilUtc.Value - nowUtc).TotalMinutes));
            lines.Add($"NetClip · 临时免打扰（剩余 {remainingMin} 分钟 · 点击恢复）");
        }
        else
        {
            lines.Add("NetClip · 已暂停监听（点击恢复）");
        }

        var lanPart = isLanSyncActive
            ? $" · LAN {onlineLanPeerCount} 台在线"
            : string.Empty;
        lines.Add($"今日 {todayCount:N0} 条 · 共 {totalCount:N0} 条{lanPart}");

        if (activeHotkeyConflictCount > 0 && hasLanSyncError)
        {
            lines.Add($"告警：{activeHotkeyConflictCount} 项热键冲突 · 局域网同步异常");
        }
        else if (activeHotkeyConflictCount > 0)
        {
            lines.Add($"告警：存在 {activeHotkeyConflictCount} 项全局热键冲突");
        }
        else if (hasLanSyncError)
        {
            lines.Add("告警：局域网同步存在连接异常");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
