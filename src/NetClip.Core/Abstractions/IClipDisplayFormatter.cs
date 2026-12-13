using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

/// <summary>
/// Stateless display formatter that maps internal clip semantic types, recording states,
/// versions, and installation modes into canonical plain-language labels aligned with CONTEXT.md.
/// </summary>
public interface IClipDisplayFormatter
{
    string FormatSemanticTypeLabel(SemanticClipKind kind);

    string FormatClipBadgeLabel(ClipboardEntry entry, bool includeLanSyncBadge = true);

    string FormatRichFormatBadge(ClipboardEntry entry);

    string FormatContentTypeLabel(ClipboardEntry entry);

    string FormatClipboardFormatName(string? rawFormatName);

    string FormatVersionLabel(string? version);

    string FormatInstallModeLabel(UpdateInstallMode mode);

    string FormatAboutSummary(string? version, UpdateInstallMode? installMode = null);

    string FormatClipboardRecordingStatus(bool isRecording);

    string FormatQuickPasteRecordingStatus(bool isRecording);

    string FormatLanSyncStatusBadge(bool isLanSyncActive);
}
