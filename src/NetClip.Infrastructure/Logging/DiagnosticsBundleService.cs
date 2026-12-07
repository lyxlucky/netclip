using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;

namespace NetClip.Infrastructure.Logging;

public sealed record DiagnosticsBundleResult(
    string BundlePath,
    int IncludedLogFiles,
    long BundleBytes);

/// <summary>
/// Exports a privacy-safe diagnostic ZIP archive containing environment metadata,
/// redacted AppSettings, and recent log files (never includes netclip.db, images, or secrets).
/// </summary>
public sealed class DiagnosticsBundleService
{
    public const long MaxIncludedLogsTotalBytes = 20L * 1024L * 1024L;
    public const int RecentLogsLookbackDays = 7;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ILogger<DiagnosticsBundleService> _logger;

    public DiagnosticsBundleService(ILogger<DiagnosticsBundleService>? logger = null)
    {
        _logger = logger ?? NullLogger<DiagnosticsBundleService>.Instance;
    }

    public async Task<DiagnosticsBundleResult> ExportBundleAsync(
        string outputZipPath,
        ResolvedStoragePaths storagePaths,
        AppSettings currentSettings,
        ClipboardStats stats,
        long dbSizeBytes,
        bool lanListenerRunning,
        int lanPeerCount,
        int hotkeyConflictCount,
        ILoggingControlService? loggingControl = null,
        int urlPreviewCacheEntries = 0,
        long urlPreviewCacheBytes = 0,
        CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        var dir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        loggingControl?.Flush();

        var tempZipPath = $"{outputZipPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var includedLogs = 0;

            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(tempZipPath, ZipArchiveMode.Create);

                // 1. environment.json (strictly metadata only, zero clipboard data)
                var envSnapshot = new
                {
                    GeneratedAtUtc = DateTimeOffset.UtcNow,
                    OsVersion = Environment.OSVersion.ToString(),
                    DotNetVersion = Environment.Version.ToString(),
                    ProcessArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                    IsPortableMode = storagePaths.IsPortableMode,
                    HasCustomDatabasePath = !string.IsNullOrWhiteSpace(storagePaths.ConfiguredCustomDatabasePath),
                    SchemaVersion = SchemaMigrator.LatestSchemaVersion,
                    DatabaseSizeBytes = dbSizeBytes,
                    TotalEntries = stats.TotalCount,
                    PinnedEntries = stats.PinnedCount,
                    ImageEntries = stats.ImageCount,
                    ImageCacheBytes = stats.ImageCacheBytes,
                    LanListenerRunning = lanListenerRunning,
                    LanPeerCount = lanPeerCount,
                    ActiveHotkeyConflictCount = hotkeyConflictCount,
                    EffectiveLogLevel = loggingControl?.EffectiveLevel.ToString() ?? currentSettings.LogLevel.ToString(),
                    LogLevelSource = loggingControl?.EffectiveLevelSource.ToString() ?? "Unknown",
                    StructuredJsonLogEnabled = loggingControl?.StructuredJsonLogEnabled ?? currentSettings.EnableStructuredJsonLog,
                    DroppedLogEvents = loggingControl?.DroppedEventCount ?? 0,
                    LatexPreviewEnabled = currentSettings.EnableLatexPreview,
                    UrlPreviewFetchMode = currentSettings.UrlPreviewFetchMode.ToString(),
                    UrlPreviewCacheEntries = urlPreviewCacheEntries,
                    UrlPreviewCacheBytes = urlPreviewCacheBytes
                };
                WriteJsonEntry(archive, "environment.json", envSnapshot);

                // 2. settings-redacted.json (strip all secrets and custom ignored paths)
                var redactedSettings = currentSettings with
                {
                    LanSyncSharedKey = string.Empty,
                    LanDeviceId = string.IsNullOrWhiteSpace(currentSettings.LanDeviceId) ? string.Empty : "[REDACTED]",
                    BaiduOcrApiKey = string.Empty,
                    BaiduOcrSecretKey = string.Empty,
                    TencentOcrSecretId = string.Empty,
                    TencentOcrSecretKey = string.Empty,
                    AliyunOcrAccessKeyId = string.Empty,
                    AliyunOcrAccessKeySecret = string.Empty,
                    IgnoredApps = [$"({currentSettings.IgnoredApps.Count} configured ignored app rules redacted)"],
                    UrlPreviewIgnoredDomains = [$"({currentSettings.UrlPreviewIgnoredDomains.Count} configured ignored preview domain rules redacted)"]
                };
                WriteJsonEntry(archive, "settings-redacted.json", redactedSettings);

                // 3. Recent log files (up to 7 days, <= 20 MB total, opened with FileShare.ReadWrite)
                if (!string.IsNullOrWhiteSpace(storagePaths.LogsDirectory) && Directory.Exists(storagePaths.LogsDirectory))
                {
                    var cutoffUtc = DateTime.UtcNow.AddDays(-RecentLogsLookbackDays);
                    long accumulatedBytes = 0;

                    var candidates = Directory.EnumerateFiles(storagePaths.LogsDirectory, "netclip-*.*", SearchOption.TopDirectoryOnly)
                        .Where(p => p.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                                    p.EndsWith(".clef", StringComparison.OrdinalIgnoreCase))
                        .Select(p => new FileInfo(p))
                        .Where(fi => fi.Exists && fi.LastWriteTimeUtc >= cutoffUtc)
                        .OrderByDescending(fi => fi.LastWriteTimeUtc)
                        .ToList();

                    foreach (var fi in candidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (accumulatedBytes + fi.Length > MaxIncludedLogsTotalBytes && includedLogs > 0)
                        {
                            break;
                        }

                        try
                        {
                            using var src = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            var entry = archive.CreateEntry($"logs/{fi.Name}", CompressionLevel.Optimal);
                            using var dst = entry.Open();
                            src.CopyTo(dst);
                            accumulatedBytes += fi.Length;
                            includedLogs++;
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }
                }
            }, ct).ConfigureAwait(false);

            File.Move(tempZipPath, outputZipPath, overwrite: true);
            var bundleBytes = new FileInfo(outputZipPath).Length;
            _logger.LogInformation(
                new EventId(8020, "DiagnosticsBundleExported"),
                "Exported diagnostics bundle '{BundleFile}' (IncludedLogs={IncludedLogFiles}, Bytes={BundleBytes}, ElapsedMs={ElapsedMs:F1}).",
                LogCorrelation.FileNameOnly(outputZipPath),
                includedLogs,
                bundleBytes,
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

            return new DiagnosticsBundleResult(outputZipPath, includedLogs, bundleBytes);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                new EventId(8021, "DiagnosticsBundleExportFailed"),
                ex,
                "Failed exporting diagnostics bundle '{BundleFile}'.",
                LogCorrelation.FileNameOnly(outputZipPath));
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
            throw;
        }
    }

    private static void WriteJsonEntry(ZipArchive archive, string entryName, object payload)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(JsonSerializer.Serialize(payload, JsonOptions));
    }
}
