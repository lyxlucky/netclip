using NetClip.Core.Abstractions;
using NetClip.Core.Localization;

namespace NetClip.Core.Services;

/// <summary>
/// Pure, stateless implementation of <see cref="IUserErrorMessageMapper"/>.
/// Guarantees that user-facing prompts use plain bilingual wording and never interpolate
/// raw exception messages, HTTP status codes, protocol tokens, or verification jargon.
/// </summary>
public sealed class UserErrorMessageMapper : IUserErrorMessageMapper
{
    private readonly ILocalizationService _localization;

    public static UserErrorMessageMapper Default { get; } = new();

    public UserErrorMessageMapper(ILocalizationService? localization = null)
    {
        _localization = localization ?? Loc.Service;
    }

    public string MapUpdateError(UpdateErrorKind kind, string? currentVersion = null)
    {
        var normalizedVersion = ClipDisplayFormatter.TryNormalizeVersion(currentVersion);

        return kind switch
        {
            UpdateErrorKind.CheckHttpError => normalizedVersion is not null
                ? _localization.Format(LKeys.Infra_Update_CheckHttpFailed, normalizedVersion)
                : _localization.GetString(LKeys.About_CheckFailed),
            UpdateErrorKind.CheckTimeout => normalizedVersion is not null
                ? _localization.Format(LKeys.Infra_Update_CheckTimeout, normalizedVersion)
                : _localization.GetString(LKeys.Infra_Update_CheckTimeoutGeneric),
            UpdateErrorKind.CheckNetworkError => _localization.GetString(LKeys.Infra_Update_CheckConnectFailed),
            UpdateErrorKind.CheckInvalidResponse => _localization.GetString(LKeys.Infra_Update_InvalidJsonResponse),
            UpdateErrorKind.CheckUnexpectedFailure => _localization.GetString(LKeys.About_CheckFailed),
            UpdateErrorKind.NoWindowsInstaller => _localization.GetString(LKeys.Infra_Update_NoWindowsInstaller),
            UpdateErrorKind.InvalidPackageFileName => _localization.GetString(LKeys.Infra_Update_InvalidFileName),
            UpdateErrorKind.InvalidPackage => _localization.GetString(LKeys.Infra_Update_PackageTooLarge),
            UpdateErrorKind.UntrustedSource => _localization.GetString(LKeys.Infra_Update_UnsafeDownloadHost),
            UpdateErrorKind.TooManyRedirects => _localization.GetString(LKeys.Infra_Update_RedirectLimitExceeded),
            UpdateErrorKind.VerificationUnavailable => _localization.GetString(LKeys.Infra_Update_MissingSha256),
            UpdateErrorKind.VerificationFailed => _localization.GetString(LKeys.Infra_Update_Sha256Mismatch),
            UpdateErrorKind.DownloadHttpError => _localization.GetString(LKeys.Infra_Update_DownloadHttpFailed),
            UpdateErrorKind.DownloadTimeout => _localization.GetString(LKeys.Infra_Update_DownloadTimeout),
            UpdateErrorKind.DownloadCancelled => _localization.GetString(LKeys.Infra_Update_DownloadCanceled),
            UpdateErrorKind.DownloadFailed => _localization.GetString(LKeys.Infra_Update_DownloadFailed),
            UpdateErrorKind.LaunchUnsupportedEnvironment => _localization.GetString(LKeys.App_Update_EnvUnsupported),
            UpdateErrorKind.LaunchInProgress => _localization.GetString(LKeys.App_Update_RestartInProgress),
            UpdateErrorKind.LaunchInvalidInstaller => _localization.GetString(LKeys.Infra_Update_InstallerMissingOrBadExt),
            UpdateErrorKind.LaunchFailedOrCancelled => _localization.GetString(LKeys.App_Update_LaunchInstallerFailed),
            _ => _localization.GetString(LKeys.About_AutoUpdateFailed)
        };
    }

    public string MapUnhandledException(Exception? exception = null)
        => _localization.GetString(LKeys.App_Status_OperationException);

    public string MapActionFailure(string? actionLabel, Exception? exception = null)
    {
        if (string.IsNullOrWhiteSpace(actionLabel))
        {
            return MapUnhandledException(exception);
        }

        return _localization.Format(LKeys.App_Status_ActionFailed, actionLabel.Trim());
    }

    public string MapAutoRestartFailure(Exception? exception = null)
        => _localization.GetString(LKeys.App_Status_AutoRestartFailed);

    public string MapDittoImportFailure(Exception? exception = null)
        => _localization.GetString(LKeys.Onboarding_ImportFailed);

    public string MapExternalOpenFailure(bool isUrl)
        => _localization.GetString(isUrl ? LKeys.About_OpenLinkFailed : LKeys.About_OpenFolderFailed);
}
