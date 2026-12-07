using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

/// <summary>
/// Supports full JSON and ZIP backup/restore (with images and rich formats)
/// as well as one-click migration from legacy Ditto SQLite (.db) databases.
/// </summary>
public sealed class DataTransferService : IDataTransferService
{
    private const string ManifestFileName = "manifest.json";
    private const string ConfigSchemaId = "netclip-config";
    private const int ConfigSchemaVersion = 2;
    private const long MaxManifestBytes = 64L * 1024 * 1024;
    private const long MaxImageEntryBytes = 64L * 1024 * 1024;

    private static readonly HashSet<string> KnownAppSettingsPropertyNames = typeof(AppSettings)
        .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(p => p.CanWrite)
        .Select(p => p.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly IClipboardRepository _repository;
    private readonly IImageStorageService _imageStorage;
    private readonly ILogger<DataTransferService> _logger;

    public DataTransferService(
        IClipboardRepository repository,
        IImageStorageService imageStorage,
        ILogger<DataTransferService>? logger = null)
    {
        _repository = repository;
        _imageStorage = imageStorage;
        _logger = logger ?? NullLogger<DataTransferService>.Instance;
    }

    public async Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        try
        {
            var manifest = await BuildManifestAsync(ct).ConfigureAwait(false);
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(manifest, JsonOptions);
            await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct).ConfigureAwait(false);
            _logger.DataExportCompleted(manifest.Entries.Count, 0, "JSON", LogCorrelation.FileNameOnly(filePath), Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return manifest.Entries.Count;
        }
        catch (Exception ex)
        {
            _logger.DataExportFailed(ex, "JSON", LogCorrelation.FileNameOnly(filePath));
            throw;
        }
    }

    public async Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        try
        {
            var groups = await _repository.GetGroupsAsync(ct).ConfigureAwait(false);
            var idSet = new HashSet<long>(entryIds);
            var entries = new List<ExportEntryDto>();
            foreach (var id in idSet)
            {
                var entry = await _repository.GetByIdAsync(id, ct).ConfigureAwait(false);
                if (entry is null) continue;
                var formats = await _repository.GetFormatsAsync(entry.Id, ct).ConfigureAwait(false);
                entries.Add(ToExportEntryDto(entry, formats));
            }

            var selectedManifest = new ExportManifest
            {
                FormatVersion = 2,
                ExportedAtUtc = DateTimeOffset.UtcNow,
                Groups = groups.Select(g => new ExportGroupDto(g.Name, g.Description, g.IconKey, g.AccentKind)).ToArray(),
                Entries = entries
            };

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            await WriteTextAtomicallyAsync(filePath, JsonSerializer.Serialize(selectedManifest, JsonOptions), ct).ConfigureAwait(false);
            _logger.DataExportCompleted(entries.Count, 0, "SelectedJSON", LogCorrelation.FileNameOnly(filePath), Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return entries.Count;
        }
        catch (Exception ex)
        {
            _logger.DataExportFailed(ex, "SelectedJSON", LogCorrelation.FileNameOnly(filePath));
            throw;
        }
    }

    public async Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        // Strip sensitive LAN PSK and machine-specific coordinates/device IDs before exporting
        var sanitized = AppSettingsSanitizer.StripMachineSpecificFieldsForExport(settings);
        IReadOnlyList<AutoRule> autoRules;
        try
        {
            autoRules = await _repository.GetAutoRulesAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            autoRules = Array.Empty<AutoRule>();
        }

        var envelope = new SettingsConfigEnvelope
        {
            Schema = ConfigSchemaId,
            Version = ConfigSchemaVersion,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Settings = sanitized,
            AutoRules = autoRules.Select(r => new ExportAutoRuleDto(
                r.Name,
                r.ConditionType,
                r.Pattern,
                r.SourceAppFilter,
                r.TargetGroupName,
                r.IsEnabled,
                r.Priority)).ToArray()
        };

        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        await WriteTextAtomicallyAsync(filePath, json, ct).ConfigureAwait(false);
        _logger.SettingsTransferCompleted("export", LogCorrelation.FileNameOnly(filePath));
    }

    public async Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default)
    {
        var package = await ImportSettingsPackageJsonAsync(filePath, ct).ConfigureAwait(false);
        return package?.Settings;
    }

    public async Task<ImportedSettingsPackage?> ImportSettingsPackageJsonAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath)) return null;
        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > MaxManifestBytes)
        {
            _logger.DataImportOversizedRejected(MaxManifestBytes, "settings_json_exceeds_limit");
            throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigSizeExceeded));
        }

        var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigEmpty));
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Loc.F(LKeys.Infra_Transfer_ConfigInvalidJson, ex.Message), ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigRootMustBeObject));
            }

            AppSettings? loaded;
            var importedRules = new List<ExportedAutoRule>();
            if (TryGetPropertyIgnoreCase(root, "$schema", out var schemaProp))
            {
                var schemaValue = schemaProp.ValueKind == JsonValueKind.String ? schemaProp.GetString() : null;
                if (!string.Equals(schemaValue, ConfigSchemaId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(Loc.F(LKeys.Infra_Transfer_ConfigUnsupportedSchema, schemaValue ?? "unknown", ConfigSchemaId));
                }

                if (!TryGetPropertyIgnoreCase(root, "settings", out var settingsProp) ||
                    settingsProp.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigMissingSettings));
                }

                loaded = settingsProp.Deserialize<AppSettings>(JsonOptions);

                if (TryGetPropertyIgnoreCase(root, "autoRules", out var rulesProp) &&
                    rulesProp.ValueKind == JsonValueKind.Array)
                {
                    try
                    {
                        var dtos = rulesProp.Deserialize<ExportAutoRuleDto[]>(JsonOptions);
                        if (dtos is not null)
                        {
                            foreach (var dto in dtos)
                            {
                                if (dto is null || string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.TargetGroupName))
                                {
                                    continue;
                                }

                                importedRules.Add(new ExportedAutoRule(
                                    dto.Name.Trim(),
                                    Enum.IsDefined(dto.ConditionType) ? dto.ConditionType : AutoRuleConditionType.Regex,
                                    dto.Pattern?.Trim() ?? string.Empty,
                                    string.IsNullOrWhiteSpace(dto.SourceAppFilter) ? null : dto.SourceAppFilter.Trim(),
                                    dto.TargetGroupName.Trim(),
                                    dto.IsEnabled,
                                    dto.Priority));
                            }
                        }
                    }
                    catch
                    {
                        // Ignore malformed autoRules section rather than failing valid settings import
                    }
                }
            }
            else
            {
                // Reject clipboard history backup manifests mistakenly selected as config JSON
                if (TryGetPropertyIgnoreCase(root, "Entries", out _) ||
                    TryGetPropertyIgnoreCase(root, "Groups", out _) ||
                    TryGetPropertyIgnoreCase(root, "FormatVersion", out _))
                {
                    throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigIsBackupFile));
                }

                var matchedKnownKeys = 0;
                foreach (var prop in root.EnumerateObject())
                {
                    if (KnownAppSettingsPropertyNames.Contains(prop.Name))
                    {
                        matchedKnownKeys++;
                    }
                }

                if (matchedKnownKeys == 0)
                {
                    throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigNoValidSettings));
                }

                loaded = root.Deserialize<AppSettings>(JsonOptions);
            }

            if (loaded is null)
            {
                throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ConfigParseFailed));
            }

            var sanitized = AppSettingsSanitizer.Sanitize(loaded);
            _logger.SettingsTransferCompleted("import", LogCorrelation.FileNameOnly(filePath));
            return new ImportedSettingsPackage(sanitized, importedRules);
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public async Task<int> ExportZipAsync(string zipFilePath, CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        var manifest = await BuildManifestAsync(ct).ConfigureAwait(false);
        var dir = Path.GetDirectoryName(zipFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempZipPath = $"{zipFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var addedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var archive = await ZipFile.OpenAsync(tempZipPath, ZipArchiveMode.Create, ct).ConfigureAwait(false))
            {
                var manifestEntry = archive.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
                await using (var manifestStream = await manifestEntry.OpenAsync(ct).ConfigureAwait(false))
                await using (var writer = new StreamWriter(manifestStream, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(JsonSerializer.Serialize(manifest, JsonOptions)).ConfigureAwait(false);
                }

                foreach (var entry in manifest.Entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.ImageFileName))
                    {
                        continue;
                    }

                    var safeImageFileName = Path.GetFileName(entry.ImageFileName);
                    if (string.IsNullOrWhiteSpace(safeImageFileName) || !addedImages.Add(safeImageFileName))
                    {
                        continue;
                    }

                    var bytes = await _imageStorage.ReadPngAsync(safeImageFileName, ct).ConfigureAwait(false);
                    if (bytes is null || bytes.Length == 0)
                    {
                        continue;
                    }

                    var zipImg = archive.CreateEntry($"images/{safeImageFileName}", CompressionLevel.NoCompression);
                    await using var imgStream = await zipImg.OpenAsync(ct).ConfigureAwait(false);
                    await imgStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                }
            }

            File.Move(tempZipPath, zipFilePath, overwrite: true);
            _logger.DataExportCompleted(manifest.Entries.Count, addedImages.Count, "ZIP", LogCorrelation.FileNameOnly(zipFilePath), Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return manifest.Entries.Count;
        }
        catch (Exception ex)
        {
            _logger.DataExportFailed(ex, "ZIP", LogCorrelation.FileNameOnly(zipFilePath));
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
            throw;
        }
    }

    public async Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException(Loc.T(LKeys.Infra_Transfer_ImportFileNotFound), filePath);
        }

        if (filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            filePath.EndsWith(".ncbak", StringComparison.OrdinalIgnoreCase))
        {
            var zipRes = await ImportZipAsync(filePath, ct).ConfigureAwait(false);
            _logger.DataImportCompleted("ZIP", zipRes.ImportedEntries, zipRes.SkippedDuplicates, zipRes.ImportedGroups, zipRes.ImportedImages, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return zipRes;
        }

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > MaxManifestBytes)
        {
            _logger.DataImportOversizedRejected(MaxManifestBytes, "json_manifest_exceeds_limit");
            throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_BackupSizeExceeded));
        }

        var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<ExportManifest>(json, JsonOptions)
                       ?? throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_BackupParseFailed));
        var jsonRes = await ApplyManifestAsync(manifest, imageResolver: null, ct).ConfigureAwait(false);
        _logger.DataImportCompleted("JSON", jsonRes.ImportedEntries, jsonRes.SkippedDuplicates, jsonRes.ImportedGroups, jsonRes.ImportedImages, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
        return jsonRes;
    }

    public async Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default)
    {
        using var scope = LogCorrelation.BeginTransferScope(_logger, out _);
        var sw = Stopwatch.GetTimestamp();
        if (!File.Exists(dittoDbPath))
        {
            throw new FileNotFoundException(Loc.T(LKeys.Infra_Transfer_DittoDbNotFound), dittoDbPath);
        }

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = dittoDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var conn = new SqliteConnection(connStr);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Verify Ditto Main table exists
        var mainCols = await GetTableColumnsAsync(conn, "Main", ct).ConfigureAwait(false);
        if (mainCols.Count == 0)
        {
            throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_DittoInvalidDb));
        }

        var hasDataTable = (await GetTableColumnsAsync(conn, "Data", ct).ConfigureAwait(false)).Count > 0;

        // 1. Read Ditto groups (bIsGroup = 1)
        var existingGroups = (await _repository.GetGroupsAsync(ct).ConfigureAwait(false))
            .ToDictionary(g => g.Name, g => g.Id, StringComparer.OrdinalIgnoreCase);
        var dittoGroupIdMap = new Dictionary<long, long>();
        var importedGroups = 0;

        if (mainCols.Contains("bIsGroup"))
        {
            await using var grpCmd = conn.CreateCommand();
            grpCmd.CommandText = "SELECT lID, mText FROM Main WHERE bIsGroup = 1;";
            await using var reader = await grpCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var dittoId = reader.GetInt64(0);
                var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (existingGroups.TryGetValue(name, out var existingId))
                {
                    dittoGroupIdMap[dittoId] = existingId;
                }
                else
                {
                    var created = await _repository.CreateGroupAsync(name, Loc.T(LKeys.Infra_Transfer_DittoGroupDescription), "folder", "secondary", ct).ConfigureAwait(false);
                    existingGroups[name] = created.Id;
                    dittoGroupIdMap[dittoId] = created.Id;
                    importedGroups++;
                }
            }
        }

        // 2. Load existing hashes so we count skipped duplicates accurately
        var existingHashes = await LoadExistingHashesAsync(ct).ConfigureAwait(false);

        // 3. Read Ditto clipboard entries (bIsGroup = 0 or NULL)
        var hasLastPaste = mainCols.Contains("lastPasteDate");
        var hasParent = mainCols.Contains("lParentID");
        var hasSticky = mainCols.Contains("stickyPosition");
        var hasDontDelete = mainCols.Contains("lDontAutoDelete");
        var hasDate = mainCols.Contains("lDate");
        var hasIsGroup = mainCols.Contains("bIsGroup");

        var selectSql = $"""
            SELECT
                lID,
                mText,
                {(hasDate ? "lDate" : "0")} AS created_sec,
                {(hasLastPaste ? "lastPasteDate" : (hasDate ? "lDate" : "0"))} AS used_sec,
                {(hasParent ? "lParentID" : "-1")} AS parent_id,
                {(hasSticky ? "stickyPosition" : "0")} AS sticky_pos,
                {(hasDontDelete ? "lDontAutoDelete" : "0")} AS dont_del
            FROM Main
            {(hasIsGroup ? "WHERE COALESCE(bIsGroup, 0) = 0" : "")}
            ORDER BY lID ASC;
            """;

        var importedEntries = 0;
        var skippedDuplicates = 0;
        var pendingBatch = new List<(ClipboardEntry Entry, IReadOnlyList<ClipboardFormatData> Formats)>();

        await using var entryCmd = conn.CreateCommand();
        entryCmd.CommandText = selectSql;
        await using var entryReader = await entryCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await entryReader.ReadAsync(ct).ConfigureAwait(false))
        {
            var dittoId = entryReader.GetInt64(0);
            var previewOrText = entryReader.IsDBNull(1) ? string.Empty : entryReader.GetString(1);
            var createdSec = entryReader.IsDBNull(2) ? 0L : entryReader.GetInt64(2);
            var usedSec = entryReader.IsDBNull(3) ? createdSec : entryReader.GetInt64(3);
            var parentId = entryReader.IsDBNull(4) ? -1L : entryReader.GetInt64(4);
            var stickyPos = entryReader.IsDBNull(5) ? 0L : entryReader.GetInt64(5);
            var dontDel = entryReader.IsDBNull(6) ? 0L : entryReader.GetInt64(6);

            string? fullText = null;
            var richFormats = new List<ClipboardFormatData>();

            if (hasDataTable)
            {
                fullText = await ReadDittoDataRowAsync(conn, dittoId, richFormats, ct).ConfigureAwait(false);
            }

            var textContent = !string.IsNullOrEmpty(fullText) ? fullText : previewOrText;
            if (string.IsNullOrWhiteSpace(textContent))
            {
                continue;
            }

            var hash = ContentHashHelper.ComputeTextHash(textContent);
            if (!existingHashes.Add(hash))
            {
                skippedDuplicates++;
                continue;
            }

            var nowFallback = DateTimeOffset.UtcNow;
            var createdAt = SafeFromUnixTimestamp(createdSec, nowFallback);
            var lastUsedAt = SafeFromUnixTimestamp(usedSec, createdAt);
            long? mappedGroupId = dittoGroupIdMap.TryGetValue(parentId, out var gid) ? gid : null;

            var payload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = textContent
            };

            var entry = new ClipboardEntry
            {
                ContentType = ClipboardContentType.Text,
                SemanticKind = SemanticClassifier.Classify(ClipboardContentType.Text, textContent),
                ContentHash = hash,
                TextContent = textContent,
                PreviewText = ContentHashHelper.BuildPreviewText(payload),
                ByteSize = Encoding.UTF8.GetByteCount(textContent),
                SourceApp = "Ditto Import",
                IsPinned = stickyPos > 0,
                NeverAutoDelete = dontDel != 0,
                GroupId = mappedGroupId,
                CreatedAtUtc = createdAt,
                LastUsedAtUtc = lastUsedAt
            };

            pendingBatch.Add((entry, richFormats));
        }

        importedEntries = await PersistImportedBatchAsync(pendingBatch, ct).ConfigureAwait(false);

        _logger.DataImportCompleted("DittoDB", importedEntries, skippedDuplicates, importedGroups, 0, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

        return new DataImportResult(importedEntries, skippedDuplicates, importedGroups, ImportedImages: 0);
    }

    private async Task<DataImportResult> ImportZipAsync(string zipFilePath, CancellationToken ct)
    {
        await using var archive = await ZipFile.OpenReadAsync(zipFilePath, ct).ConfigureAwait(false);
        var manifestEntry = archive.GetEntry(ManifestFileName)
                            ?? throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ZipMissingManifest));

        ExportManifest manifest;
        await using (var stream = await manifestEntry.OpenAsync(ct).ConfigureAwait(false))
        {
            var manifestBytes = await ReadStreamBoundedAsync(stream, MaxManifestBytes, Loc.T(LKeys.Infra_Transfer_ZipManifestTooLarge), ct)
                .ConfigureAwait(false);
            var jsonSpan = manifestBytes.AsSpan();
            if (jsonSpan.Length >= 3 && jsonSpan[0] == 0xEF && jsonSpan[1] == 0xBB && jsonSpan[2] == 0xBF)
            {
                jsonSpan = jsonSpan[3..];
            }

            manifest = JsonSerializer.Deserialize<ExportManifest>(jsonSpan, JsonOptions)
                       ?? throw new InvalidDataException(Loc.T(LKeys.Infra_Transfer_ZipManifestParseFailed));
        }

        return await ApplyManifestAsync(
            manifest,
            imageResolver: fileName =>
            {
                var safeName = Path.GetFileName(fileName);
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    return null;
                }

                var imgEntry = archive.GetEntry($"images/{safeName}");
                if (imgEntry is null) return null;
                using var s = imgEntry.Open();
                return ReadStreamBoundedSync(s, MaxImageEntryBytes, Loc.F(LKeys.Infra_Transfer_ZipImageTooLarge, safeName));
            },
            ct).ConfigureAwait(false);
    }

    private async Task<ExportManifest> BuildManifestAsync(CancellationToken ct)
    {
        var groups = await _repository.GetGroupsAsync(ct).ConfigureAwait(false);
        var allEntries = new List<ClipboardEntry>();
        var offset = 0;
        const int batchSize = 500;
        while (true)
        {
            var page = await _repository.QueryAsync(new ClipboardQuery { Limit = batchSize, Offset = offset }, ct).ConfigureAwait(false);
            allEntries.AddRange(page);
            if (page.Count < batchSize)
            {
                break;
            }

            offset += page.Count;
        }

        var exportedEntries = new List<ExportEntryDto>(allEntries.Count);
        foreach (var e in allEntries)
        {
            IReadOnlyList<ClipboardFormatData> formats = e.AvailableFormats.Count > 0
                ? await _repository.GetFormatsAsync(e.Id, ct).ConfigureAwait(false)
                : Array.Empty<ClipboardFormatData>();
            exportedEntries.Add(ToExportEntryDto(e, formats));
        }

        return new ExportManifest
        {
            FormatVersion = 2,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Groups = groups.Select(g => new ExportGroupDto(g.Name, g.Description, g.IconKey, g.AccentKind)).ToArray(),
            Entries = exportedEntries
        };
    }

    private async Task<DataImportResult> ApplyManifestAsync(
        ExportManifest manifest,
        Func<string, byte[]?>? imageResolver,
        CancellationToken ct)
    {
        var existingGroups = (await _repository.GetGroupsAsync(ct).ConfigureAwait(false))
            .ToDictionary(g => g.Name, g => g.Id, StringComparer.OrdinalIgnoreCase);
        var importedGroups = 0;

        var manifestGroups = manifest.Groups ?? Array.Empty<ExportGroupDto>();
        foreach (var g in manifestGroups)
        {
            if (g is null || string.IsNullOrWhiteSpace(g.Name) || existingGroups.ContainsKey(g.Name))
            {
                continue;
            }

            var created = await _repository.CreateGroupAsync(
                g.Name.Trim(),
                g.Description ?? string.Empty,
                string.IsNullOrWhiteSpace(g.IconKey) ? "folder" : g.IconKey,
                string.IsNullOrWhiteSpace(g.AccentKind) ? "secondary" : g.AccentKind,
                ct).ConfigureAwait(false);
            existingGroups[created.Name] = created.Id;
            importedGroups++;
        }

        var existingHashes = await LoadExistingHashesAsync(ct).ConfigureAwait(false);
        var skippedDuplicates = 0;
        var importedImages = 0;

        var manifestEntries = manifest.Entries ?? [];
        var pendingBatch = new List<(ClipboardEntry Entry, IReadOnlyList<ClipboardFormatData> Formats)>(manifestEntries.Count);
        foreach (var dto in manifestEntries)
        {
            if (dto is null || string.IsNullOrWhiteSpace(dto.ContentHash))
            {
                continue;
            }

            if (existingHashes.Contains(dto.ContentHash))
            {
                skippedDuplicates++;
                continue;
            }
            string? savedImagePath = imageResolver is null || string.IsNullOrWhiteSpace(dto.ImageFileName)
                ? null
                : Path.GetFileName(dto.ImageFileName);
            var (effectiveContentHash, hashRegistered) = (dto.ContentHash, false);
            if (dto.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(savedImagePath))
            {
                var imgBytes = imageResolver?.Invoke(savedImagePath);
                if (imgBytes is { Length: >= 4 } && HasPngSignature(imgBytes))
                {
                    var safeImageHash = ContentHashHelper.ComputeImageHash(imgBytes);
                    if (!existingHashes.Add(safeImageHash)) { skippedDuplicates++; continue; }
                    savedImagePath = await _imageStorage.SavePngAsync(safeImageHash, imgBytes, ct).ConfigureAwait(false);
                    (effectiveContentHash, hashRegistered) = (safeImageHash, true);
                    importedImages++;
                }
                else if (imgBytes is not null)
                {
                    _logger.DataImportSkippedInvalidImage(savedImagePath);
                    savedImagePath = null;
                }
            }
            if (!hashRegistered && !existingHashes.Add(effectiveContentHash)) { skippedDuplicates++; continue; }

            long? groupId = !string.IsNullOrWhiteSpace(dto.GroupName) && existingGroups.TryGetValue(dto.GroupName, out var gid)
                ? gid
                : null;

            var entry = new ClipboardEntry
            {
                ContentType = dto.ContentType,
                SemanticKind = dto.SemanticKind,
                ContentHash = effectiveContentHash,
                TextContent = dto.TextContent,
                PreviewText = dto.PreviewText ?? string.Empty,
                Alias = dto.Alias,
                ImagePath = savedImagePath,
                ImageWidth = dto.ImageWidth,
                ImageHeight = dto.ImageHeight,
                FilePaths = dto.FilePaths ?? Array.Empty<string>(),
                ByteSize = dto.ByteSize,
                SourceApp = dto.SourceApp,
                IsPinned = dto.IsPinned,
                NeverAutoDelete = dto.NeverAutoDelete,
                HotkeyGesture = dto.HotkeyGesture,
                PasteCount = dto.PasteCount,
                GroupId = groupId,
                IsFromLan = dto.IsFromLan,
                OriginDeviceName = dto.OriginDeviceName,
                OriginDeviceIp = dto.OriginDeviceIp,
                CreatedAtUtc = dto.CreatedAtUtc == default ? DateTimeOffset.UtcNow : dto.CreatedAtUtc,
                LastUsedAtUtc = dto.LastUsedAtUtc == default ? DateTimeOffset.UtcNow : dto.LastUsedAtUtc
            };

            IReadOnlyList<ClipboardFormatData> formats = Array.Empty<ClipboardFormatData>();
            if (dto.Formats is { Length: > 0 })
            {
                var parsedFormats = new List<ClipboardFormatData>(dto.Formats.Length);
                foreach (var fmt in dto.Formats)
                {
                    if (fmt is null || string.IsNullOrWhiteSpace(fmt.FormatName) || string.IsNullOrWhiteSpace(fmt.Base64Data))
                    {
                        continue;
                    }

                    try
                    {
                        parsedFormats.Add(new ClipboardFormatData(fmt.FormatName, Convert.FromBase64String(fmt.Base64Data)));
                    }
                    catch (FormatException)
                    {
                    }
                }

                formats = parsedFormats;
            }

            pendingBatch.Add((entry, formats));
        }

        var importedEntries = await PersistImportedBatchAsync(pendingBatch, ct).ConfigureAwait(false);
        return new DataImportResult(importedEntries, skippedDuplicates, importedGroups, importedImages);
    }

    private async Task<int> PersistImportedBatchAsync(
        IReadOnlyList<(ClipboardEntry Entry, IReadOnlyList<ClipboardFormatData> Formats)> batch,
        CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return 0;
        }

        if (_repository is SqliteClipboardRepository sqliteRepo)
        {
            return await sqliteRepo.ImportBatchAsync(batch, ct).ConfigureAwait(false);
        }

        var count = 0;
        foreach (var (entry, formats) in batch)
        {
            var saved = await _repository.UpsertAsync(entry, ct).ConfigureAwait(false);
            if (formats.Count > 0)
            {
                await _repository.SaveFormatsAsync(saved.Id, formats, ct).ConfigureAwait(false);
            }

            count++;
        }

        return count;
    }

    private async Task<HashSet<string>> LoadExistingHashesAsync(CancellationToken ct)
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        const int pageSize = 500;
        while (true)
        {
            var page = await _repository.QueryAsync(new ClipboardQuery { Limit = pageSize, Offset = offset }, ct).ConfigureAwait(false);
            foreach (var e in page)
            {
                hashes.Add(e.ContentHash);
            }

            if (page.Count < pageSize)
            {
                break;
            }

            offset += page.Count;
        }

        return hashes;
    }

    private static async Task<HashSet<string>> GetTableColumnsAsync(SqliteConnection conn, string tableName, CancellationToken ct)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            cols.Add(reader.GetString(1));
        }

        return cols;
    }

    private static async Task<string?> ReadDittoDataRowAsync(
        SqliteConnection conn,
        long parentId,
        List<ClipboardFormatData> richFormats,
        CancellationToken ct)
    {
        string? fullText = null;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT strClipBoardFormat, ooData FROM Data WHERE lParentID = @pid;";
        cmd.Parameters.AddWithValue("@pid", parentId);

        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                {
                    continue;
                }

                var format = reader.GetString(0);
                if (reader[1] is not byte[] blob || blob.Length == 0)
                {
                    continue;
                }

                if (format.Equals("CF_UNICODETEXT", StringComparison.OrdinalIgnoreCase))
                {
                    var decoded = Encoding.Unicode.GetString(blob).TrimEnd('\0');
                    if (!string.IsNullOrEmpty(decoded))
                    {
                        fullText = decoded;
                    }
                }
                else if (format.Equals("CF_TEXT", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(fullText))
                {
                    fullText = Encoding.UTF8.GetString(blob).TrimEnd('\0');
                }
                else if (format.Equals(ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase) ||
                         format.Equals("CF_HTML", StringComparison.OrdinalIgnoreCase))
                {
                    richFormats.Add(new ClipboardFormatData(ClipboardFormatNames.Html, TrimTrailingNulls(blob)));
                }
                else if (format.Equals(ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase) ||
                         format.Equals("CF_RTF", StringComparison.OrdinalIgnoreCase))
                {
                    richFormats.Add(new ClipboardFormatData(ClipboardFormatNames.Rtf, TrimTrailingNulls(blob)));
                }
            }
        }
        catch (SqliteException)
        {
            // Some Ditto versions have different column casing or empty Data tables; safely fall back to Main.mText
        }

        return fullText;
    }

    private static DateTimeOffset SafeFromUnixTimestamp(long raw, DateTimeOffset fallback)
    {
        if (raw <= 0)
        {
            return fallback;
        }

        // Standard Unix seconds (up to year 9999 = 253402300799)
        const long maxSeconds = 253_402_300_799L;
        if (raw <= maxSeconds)
        {
            // Heuristic: values >= 10^11 are almost certainly Unix milliseconds rather than year 5138+
            if (raw >= 100_000_000_000L)
            {
                try
                {
                    return DateTimeOffset.FromUnixTimeMilliseconds(raw);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return fallback;
                }
            }

            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(raw);
            }
            catch (ArgumentOutOfRangeException)
            {
                return fallback;
            }
        }

        // Larger values: try milliseconds if within valid range, otherwise safely fall back
        const long maxMilliseconds = 253_402_300_799_999L;
        if (raw <= maxMilliseconds)
        {
            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(raw);
            }
            catch (ArgumentOutOfRangeException)
            {
                return fallback;
            }
        }

        return fallback;
    }

    private static byte[] TrimTrailingNulls(byte[] bytes)
    {
        var end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0)
        {
            end--;
        }

        return end == bytes.Length ? bytes : bytes[..end];
    }

    private sealed class ExportManifest
    {
        public int FormatVersion { get; set; } = 1;
        public DateTimeOffset ExportedAtUtc { get; set; }
        public ExportGroupDto[] Groups { get; set; } = Array.Empty<ExportGroupDto>();
        public List<ExportEntryDto> Entries { get; set; } = new();
    }

    private sealed record ExportGroupDto(string Name, string? Description, string? IconKey, string? AccentKind);
    private sealed record ExportFormatDto(string FormatName, string Base64Data);
    private sealed record ExportAutoRuleDto(
        string Name,
        AutoRuleConditionType ConditionType,
        string Pattern,
        string? SourceAppFilter,
        string TargetGroupName,
        bool IsEnabled,
        int Priority);

    private sealed class SettingsConfigEnvelope
    {
        [System.Text.Json.Serialization.JsonPropertyName("$schema")]
        public string Schema { get; set; } = ConfigSchemaId;
        [System.Text.Json.Serialization.JsonPropertyName("version")]
        public int Version { get; set; } = ConfigSchemaVersion;
        [System.Text.Json.Serialization.JsonPropertyName("exportedAtUtc")]
        public DateTimeOffset ExportedAtUtc { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("settings")]
        public AppSettings Settings { get; set; } = new();
        [System.Text.Json.Serialization.JsonPropertyName("autoRules")]
        public ExportAutoRuleDto[] AutoRules { get; set; } = Array.Empty<ExportAutoRuleDto>();
    }

    private static ExportEntryDto ToExportEntryDto(ClipboardEntry entry, IReadOnlyList<ClipboardFormatData> formats) => new()
    {
        ContentType = entry.ContentType,
        SemanticKind = entry.SemanticKind,
        ContentHash = entry.ContentHash,
        TextContent = entry.TextContent,
        PreviewText = entry.PreviewText,
        Alias = entry.Alias,
        ImageFileName = entry.ImagePath,
        ImageWidth = entry.ImageWidth,
        ImageHeight = entry.ImageHeight,
        FilePaths = entry.FilePaths.ToArray(),
        ByteSize = entry.ByteSize,
        SourceApp = entry.SourceApp,
        IsPinned = entry.IsPinned,
        NeverAutoDelete = entry.NeverAutoDelete,
        HotkeyGesture = entry.HotkeyGesture,
        PasteCount = entry.PasteCount,
        GroupName = entry.GroupName,
        IsFromLan = entry.IsFromLan,
        OriginDeviceName = entry.OriginDeviceName,
        OriginDeviceIp = entry.OriginDeviceIp,
        CreatedAtUtc = entry.CreatedAtUtc,
        LastUsedAtUtc = entry.LastUsedAtUtc,
        Formats = formats.Select(f => new ExportFormatDto(f.FormatName, Convert.ToBase64String(f.Data))).ToArray()
    };

    private static bool HasPngSignature(byte[] bytes) =>
        bytes.Length >= 4 &&
        bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    private static async Task WriteTextAtomicallyAsync(string targetPath, string content, CancellationToken ct)
    {
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, Encoding.UTF8, ct).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private async Task<byte[]> ReadStreamBoundedAsync(Stream stream, long maxBytes, string errorMessage, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                _logger.DataImportOversizedRejected(maxBytes, "zip_manifest_exceeds_limit");
                throw new InvalidDataException(errorMessage);
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private byte[] ReadStreamBoundedSync(Stream stream, long maxBytes, string errorMessage)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                _logger.DataImportOversizedRejected(maxBytes, "zip_image_exceeds_limit");
                throw new InvalidDataException(errorMessage);
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private sealed class ExportEntryDto
    {
        public ClipboardContentType ContentType { get; set; }
        public SemanticClipKind SemanticKind { get; set; }
        public string ContentHash { get; set; } = string.Empty;
        public string? TextContent { get; set; }
        public string? PreviewText { get; set; }
        public string? Alias { get; set; }
        public string? ImageFileName { get; set; }
        public int? ImageWidth { get; set; }
        public int? ImageHeight { get; set; }
        public string[]? FilePaths { get; set; }
        public long ByteSize { get; set; }
        public string? SourceApp { get; set; }
        public bool IsPinned { get; set; }
        public bool NeverAutoDelete { get; set; }
        public string? HotkeyGesture { get; set; }
        public int PasteCount { get; set; }
        public string? GroupName { get; set; }
        public bool IsFromLan { get; set; }
        public string? OriginDeviceName { get; set; }
        public string? OriginDeviceIp { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset LastUsedAtUtc { get; set; }
        public ExportFormatDto[]? Formats { get; set; }
    }
}
