using NetClip.Core.Localization;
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
            lines.Add(settings.HasQuickPasteHotkey
                ? Loc.F(LKeys.Tray_Tip_ListeningWithHotkey, settings.FormatHotkeyDisplay())
                : Loc.T(LKeys.Tray_Tip_Listening));
        }
        else if (isTemporarilyPaused && pausedUntilUtc.HasValue)
        {
            var remainingMin = Math.Max(1, (int)Math.Ceiling((pausedUntilUtc.Value - nowUtc).TotalMinutes));
            lines.Add(Loc.F(LKeys.Tray_Tip_TempPaused, remainingMin));
        }
        else
        {
            lines.Add(Loc.T(LKeys.Tray_Tip_Paused));
        }

        var lanPart = isLanSyncActive
            ? Loc.F(LKeys.Tray_Tip_LanOnlinePart, onlineLanPeerCount)
            : string.Empty;
        lines.Add(Loc.F(LKeys.Tray_Tip_StatsLine, todayCount, totalCount, lanPart));

        if (activeHotkeyConflictCount > 0 && hasLanSyncError)
        {
            lines.Add(Loc.F(LKeys.Tray_Tip_WarnHotkeyAndLan, activeHotkeyConflictCount));
        }
        else if (activeHotkeyConflictCount > 0)
        {
            lines.Add(Loc.F(LKeys.Tray_Tip_WarnHotkey, activeHotkeyConflictCount));
        }
        else if (hasLanSyncError)
        {
            lines.Add(Loc.T(LKeys.Tray_Tip_WarnLan));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
