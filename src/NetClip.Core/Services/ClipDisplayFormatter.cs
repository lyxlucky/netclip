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

    public string FormatClipBadgeLabel(ClipboardEntry entry, bool includeLanSyncBadge = true)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (includeLanSyncBadge && entry.IsFromLan)
        {
            return _localization.GetString(LKeys.Inspector_BadgeSync);
        }

        if (entry.ContentType == ClipboardContentType.Image)
        {
            return FormatSemanticTypeLabel(SemanticClipKind.Image);
        }

        if (entry.ContentType == ClipboardContentType.Files)
        {
            return FormatSemanticTypeLabel(SemanticClipKind.Files);
        }

        if (entry.SemanticKind != SemanticClipKind.Text)
        {
            return FormatSemanticTypeLabel(entry.SemanticKind);
        }

        if (entry.HasRichFormats)
        {
            return _localization.GetString(LKeys.Display_Semantic_RichText);
        }

        return FormatSemanticTypeLabel(SemanticClipKind.Text);
    }

    public string FormatRichFormatBadge(ClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.HasRichFormats
            ? _localization.GetString(LKeys.Display_Semantic_RichText)
            : string.Empty;
    }

    public string FormatContentTypeLabel(ClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ContentType == ClipboardContentType.Image)
        {
            return _localization.GetString(LKeys.Display_Semantic_Image);
        }

        if (entry.ContentType == ClipboardContentType.Files)
        {
            return _localization.GetString(LKeys.Display_Content_FileList);
        }

        if (entry.SemanticKind == SemanticClipKind.Json)
        {
            return _localization.GetString(LKeys.Display_Content_Json);
        }

        var text = entry.TextContent.AsSpan().TrimStart();
        if (LooksLikeSql(text))
        {
            return _localization.GetString(LKeys.Display_Content_Sql);
        }

        if (!text.IsEmpty && text[0] == '<' && text.IndexOf('>') > 0)
        {
            return _localization.GetString(LKeys.Display_Content_Markup);
        }

        return entry.SemanticKind switch
        {
            SemanticClipKind.Cli => _localization.GetString(LKeys.Display_Content_Command),
            SemanticClipKind.Code => _localization.GetString(LKeys.Display_Content_Code),
            SemanticClipKind.Link => _localization.GetString(LKeys.Display_Content_WebLink),
            SemanticClipKind.Latex => _localization.GetString(LKeys.Display_Content_MathFormula),
            _ => entry.HasRichFormats
                ? _localization.GetString(LKeys.Display_Semantic_RichText)
                : _localization.GetString(LKeys.Display_Content_PlainText)
        };
    }

    public string FormatClipboardFormatName(string? rawFormatName)
    {
        if (string.IsNullOrWhiteSpace(rawFormatName))
        {
            return _localization.GetString(LKeys.Display_Format_Additional);
        }

        var normalized = rawFormatName.Trim();

        if (normalized.Equals(ClipboardFormatNames.UnicodeText, StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("CF_TEXT", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("UnicodeText", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_PlainText);
        }

        if (normalized.Equals(ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("HTML", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("text/html", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Format_WebText);
        }

        if (normalized.Equals(ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("RTF", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("text/rtf", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("application/rtf", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Format_StyledText);
        }

        if (normalized.Equals("PNG / CF_DIB", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("PNG", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("CF_DIB", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("CF_DIBV5", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("CF_BITMAP", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Semantic_Image);
        }

        if (normalized.Equals("CF_HDROP", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("FileDrop", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Files", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("application/x-windows-hdrop", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_FileList);
        }

        if (normalized.Equals("application/x-tex", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("text/x-tex", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("LaTeX", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_MathFormula);
        }

        if (normalized.Equals("text/uri-list", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_WebLink);
        }

        if (normalized.Equals("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_Json);
        }

        if (normalized.Equals("application/sql", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_Sql);
        }

        if (normalized.Equals("application/xaml+xml", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("text/xml", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_Markup);
        }

        if (normalized.Equals("text/x-shellscript", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_Command);
        }

        if (normalized.Equals("text/x-source-code", StringComparison.OrdinalIgnoreCase))
        {
            return _localization.GetString(LKeys.Display_Content_Code);
        }

        return _localization.GetString(LKeys.Display_Format_Additional);
    }

    private static bool LooksLikeSql(ReadOnlySpan<char> text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length < 5)
        {
            return false;
        }

        return trimmed.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("INSERT ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("UPDATE ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("WITH ", StringComparison.OrdinalIgnoreCase);
    }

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

    public string FormatQuickPasteRecordingStatus(bool isRecording)
        => isRecording
            ? _localization.GetString(LKeys.MainFluent_QuickFooterListening)
            : _localization.GetString(LKeys.MainFluent_QuickFooterPaused);

    public string FormatLanSyncStatusBadge(bool isLanSyncActive)
        => isLanSyncActive
            ? _localization.GetString(LKeys.Display_Lan_EncryptedSync)
            : _localization.GetString(LKeys.TrayPopover_NotEnabled);
}
