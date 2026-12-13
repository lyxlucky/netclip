namespace NetClip.Core.Abstractions;

/// <summary>
/// Structured failure categories for the auto-update workflow.
/// </summary>
public enum UpdateErrorKind
{
    CheckHttpError = 0,
    CheckTimeout = 1,
    CheckNetworkError = 2,
    CheckInvalidResponse = 3,
    CheckUnexpectedFailure = 4,
    NoWindowsInstaller = 5,
    InvalidPackageFileName = 6,
    InvalidPackage = 7,
    UntrustedSource = 8,
    TooManyRedirects = 9,
    VerificationUnavailable = 10,
    VerificationFailed = 11,
    DownloadHttpError = 12,
    DownloadTimeout = 13,
    DownloadCancelled = 14,
    DownloadFailed = 15,
    LaunchUnsupportedEnvironment = 16,
    LaunchInProgress = 17,
    LaunchInvalidInstaller = 18,
    LaunchFailedOrCancelled = 19
}

/// <summary>
/// Structured failure categories for math formula parsing and rendering.
/// </summary>
public enum LatexErrorKind
{
    Empty = 0,
    TooLong = 1,
    NestingLimitExceeded = 2,
    InvalidCommand = 3,
    MissingToken = 4,
    UnexpectedToken = 5,
    InvalidDelimiter = 6,
    SyntaxError = 7,
    EmptyLayout = 8,
    RenderFailed = 9
}

/// <summary>
/// Stateless boundary mapper that converts internal failures into plain-language,
/// localized cause + next-step guidance for the UI without leaking raw error codes
/// or exception text. Technical details remain exclusively in structured logs.
/// </summary>
public interface IUserErrorMessageMapper
{
    string MapUpdateError(UpdateErrorKind kind, string? currentVersion = null);

    string MapLatexError(LatexErrorKind kind, int? limit = null);

    string MapLatexError(LatexErrorKind? kind, string? rawParserError, int? limit = null);

    string MapLatexErrorFromRaw(string? rawParserError, int? limit = null);

    string MapUnhandledException(Exception? exception = null);

    string MapActionFailure(string? actionLabel, Exception? exception = null);

    string MapAutoRestartFailure(Exception? exception = null);

    string MapDittoImportFailure(Exception? exception = null);

    string MapExternalOpenFailure(bool isUrl);
}
