using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// Pure, stateless implementation of <see cref="IClipDisplayFormatter"/>.
/// </summary>
public sealed class ClipDisplayFormatter : IClipDisplayFormatter
{
    private readonly ILocalizationService _localization;

    public static ClipDisplayFormatter Default { get; } = new();

    public ClipDisplayFormatter(ILocalizationService? localization = null)
    {
        _localization = localization ?? Loc.Service;
    }

    public string FormatSemanticTypeLabel(SemanticClipKind kind) => kind switch
    {
        SemanticClipKind.Code => _localization.GetString(LKeys.Display_Semantic_Code),
        SemanticClipKind.Json => _localization.GetString(LKeys.Display_Semantic_Json),
        SemanticClipKind.Cli => _localization.GetString(LKeys.Display_Semantic_Cli),
        SemanticClipKind.Link => _localization.GetString(LKeys.Display_Semantic_Link),
        SemanticClipKind.Image => _localization.GetString(LKeys.Display_Semantic_Image),
        SemanticClipKind.Files => _localization.GetString(LKeys.Display_Semantic_Files),
        SemanticClipKind.Latex => _localization.GetString(LKeys.Display_Semantic_Latex),
        _ => _localization.GetString(LKeys.Display_Semantic_Text)
    };

    public string FormatVersionLabel(string? version)
    {
        var normalized = TryNormalizeVersion(version);
        return normalized is null ? "v1.0.0" : $"v{normalized}";
    }

    internal static string? TryNormalizeVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return null;
        }

        var trimmed = rawVersion.Trim();
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        trimmed = trimmed.TrimStart('v', 'V').Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    public string FormatInstallModeLabel(UpdateInstallMode mode) => mode switch
    {
        UpdateInstallMode.InnoUser => _localization.GetString(LKeys.About_BadgeInnoUser),
        UpdateInstallMode.InnoMachine => _localization.GetString(LKeys.About_BadgeInnoMachine),
        UpdateInstallMode.Portable => _localization.GetString(LKeys.About_BadgePortable),
        UpdateInstallMode.Development => _localization.GetString(LKeys.About_BadgeDev),
        _ => string.Empty
    };

    public string FormatAboutSummary(string? version, UpdateInstallMode? installMode = null)
    {
        var versionLabel = FormatVersionLabel(version);
        if (!installMode.HasValue)
        {
            return versionLabel;
        }

        var modeLabel = FormatInstallModeLabel(installMode.Value);
        return string.IsNullOrWhiteSpace(modeLabel)
            ? versionLabel
            : $"{versionLabel} · {modeLabel}";
    }

    public string FormatClipboardRecordingStatus(bool isRecording)
        => isRecording
            ? _localization.GetString(LKeys.Display_Recording_Active)
            : _localization.GetString(LKeys.Display_Recording_Paused);
}
