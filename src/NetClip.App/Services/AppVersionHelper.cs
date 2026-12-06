using System.Reflection;
using Avalonia.Controls;
using NetClip.Infrastructure.Data;

namespace NetClip.App.Services;

/// <summary>
/// Dynamic version &amp; runtime metadata helper shared by SettingsWindow and AboutDialog.
/// </summary>
public static class AppVersionHelper
{
    public static string GetAppVersion()
    {
        var asm = typeof(AppVersionHelper).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            var clean = plusIdx > 0 ? info[..plusIdx] : info;
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean.TrimStart('v', 'V');
            }
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    public static string GetAvaloniaVersion()
    {
        var ver = typeof(Window).Assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "12.1";
    }

    public static string BuildSettingsHeaderVersionLabel()
        => $"v{GetAppVersion()} · Avalonia {GetAvaloniaVersion()}";

    public static string BuildRuntimeSummary()
        => $".NET {Environment.Version.Major} · Avalonia {GetAvaloniaVersion()} · SQLite WAL/FTS5 (v{SchemaMigrator.LatestSchemaVersion})";
}
