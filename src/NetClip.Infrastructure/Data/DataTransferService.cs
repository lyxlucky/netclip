using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.Infrastructure.Data;

/// <summary>
/// Supports full JSON and ZIP backup/restore (with images and rich formats)
/// as well as one-click migration from legacy Ditto SQLite (.db) databases.
/// </summary>
public sealed class DataTransferService : IDataTransferService
{
    private const string ManifestFileName = "manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly IClipboardRepository _repository;
    private readonly IImageStorageService _imageStorage;
    private readonly IAppLogger _logger;

    public DataTransferService(
        IClipboardRepository repository,
        IImageStorageService imageStorage,
        IAppLogger? logger = null)
    {
        _repository = repository;
        _imageStorage = imageStorage;
        _logger = logger ?? NullAppLogger.Instance;
    }

    public async Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default)
    {
        var manifest = await BuildManifestAsync(ct).ConfigureAwait(false);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct).ConfigureAwait(false);
        _logger.LogInfo(nameof(DataTransferService), $"Exported {manifest.Entries.Count} entries to JSON '{filePath}'.");
        return manifest.Entries.Count;
    }

    public async Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default)
    {
        var manifest = await BuildManifestAsync(ct).ConfigureAwait(false);
        var idSet = new HashSet<long>(entryIds);
        var entries = new List<ExportEntryDto>();
        foreach (var id in idSet)
        {
            var entry = await _repository.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (entry is null) continue;
            var formats = await _repository.GetFormatsAsync(entry.Id, ct).ConfigureAwait(false);
            entries.Add(new ExportEntryDto
            {
                ContentType = entry.ContentType,
                SemanticKind = entry.SemanticKind,
                ContentHash = entry.ContentHash,
                TextContent = entry.TextContent,
                PreviewText = entry.PreviewText,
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
                CreatedAtUtc = entry.CreatedAtUtc,
                LastUsedAtUtc = entry.LastUsedAtUtc,
                Formats = formats.Select(f => new ExportFormatDto(f.FormatName, Convert.ToBase64String(f.Data))).ToArray()
            });
        }

        var selectedManifest = new ExportManifest
        {
            FormatVersion = manifest.FormatVersion,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Groups = manifest.Groups,
            Entries = entries
        };

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(filePath, JsonSerializer.Serialize(selectedManifest, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
        return entries.Count;
    }

    public async Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct).ConfigureAwait(false);
    }

    public async Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath)) return null;
        var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
    }

    public async Task<int> ExportZipAsync(string zipFilePath, CancellationToken ct = default)
    {
        var manifest = await BuildManifestAsync(ct).ConfigureAwait(false);
        var dir = Path.GetDirectoryName(zipFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(zipFilePath))
        {
            File.Delete(zipFilePath);
        }

        using var archive = ZipFile.Open(zipFilePath, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
        await using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
        {
            await writer.WriteAsync(JsonSerializer.Serialize(manifest, JsonOptions)).ConfigureAwait(false);
        }

        var addedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.ImageFileName) || !addedImages.Add(entry.ImageFileName))
            {
                continue;
            }

            var bytes = await _imageStorage.ReadPngAsync(entry.ImageFileName, ct).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0)
            {
                continue;
            }

            var zipImg = archive.CreateEntry($"images/{entry.ImageFileName}", CompressionLevel.NoCompression);
            await using var imgStream = zipImg.Open();
            await imgStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }

        _logger.LogInfo(nameof(DataTransferService), $"Exported {manifest.Entries.Count} entries and {addedImages.Count} images to ZIP '{zipFilePath}'.");
        return manifest.Entries.Count;
    }

    public async Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("找不到导入文件。", filePath);
        }

        if (filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            filePath.EndsWith(".ncbak", StringComparison.OrdinalIgnoreCase))
        {
            return await ImportZipAsync(filePath, ct).ConfigureAwait(false);
        }

        var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<ExportManifest>(json, JsonOptions)
                       ?? throw new InvalidDataException("无法解析 NetClip JSON 导出文件。");
        return await ApplyManifestAsync(manifest, imageResolver: null, ct).ConfigureAwait(false);
    }

    public async Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default)
    {
        if (!File.Exists(dittoDbPath))
        {
            throw new FileNotFoundException("找不到 Ditto 数据库文件。", dittoDbPath);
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
            throw new InvalidDataException("所选文件不是有效的 Ditto SQLite 数据库（缺少 Main 表）。");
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
                    var created = await _repository.CreateGroupAsync(name, "从 Ditto 迁移导入的分组", "folder", "secondary", ct).ConfigureAwait(false);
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

            var createdAt = createdSec > 0 ? DateTimeOffset.FromUnixTimeSeconds(createdSec) : DateTimeOffset.UtcNow;
            var lastUsedAt = usedSec > 0 ? DateTimeOffset.FromUnixTimeSeconds(usedSec) : createdAt;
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

            var saved = await _repository.UpsertAsync(entry, ct).ConfigureAwait(false);
            if (richFormats.Count > 0)
            {
                await _repository.SaveFormatsAsync(saved.Id, richFormats, ct).ConfigureAwait(false);
            }

            importedEntries++;
        }

        _logger.LogInfo(
            nameof(DataTransferService),
            $"Ditto migration finished from '{dittoDbPath}': imported {importedEntries} entries, {importedGroups} groups, skipped {skippedDuplicates} duplicates.");

        return new DataImportResult(importedEntries, skippedDuplicates, importedGroups, ImportedImages: 0);
    }

    private async Task<DataImportResult> ImportZipAsync(string zipFilePath, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zipFilePath);
        var manifestEntry = archive.GetEntry(ManifestFileName)
                            ?? throw new InvalidDataException("ZIP 压缩包中缺少 manifest.json。");

        ExportManifest manifest;
        await using (var stream = manifestEntry.Open())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            var json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize<ExportManifest>(json, JsonOptions)
                       ?? throw new InvalidDataException("无法解析 ZIP 中的 manifest.json。");
        }

        return await ApplyManifestAsync(
            manifest,
            imageResolver: fileName =>
            {
                var imgEntry = archive.GetEntry($"images/{fileName}");
                if (imgEntry is null) return null;
                using var s = imgEntry.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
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
            var formats = await _repository.GetFormatsAsync(e.Id, ct).ConfigureAwait(false);
            exportedEntries.Add(new ExportEntryDto
            {
                ContentType = e.ContentType,
                SemanticKind = e.SemanticKind,
                ContentHash = e.ContentHash,
                TextContent = e.TextContent,
                PreviewText = e.PreviewText,
                ImageFileName = e.ImagePath,
                ImageWidth = e.ImageWidth,
                ImageHeight = e.ImageHeight,
                FilePaths = e.FilePaths.ToArray(),
                ByteSize = e.ByteSize,
                SourceApp = e.SourceApp,
                IsPinned = e.IsPinned,
                NeverAutoDelete = e.NeverAutoDelete,
                HotkeyGesture = e.HotkeyGesture,
                PasteCount = e.PasteCount,
                GroupName = e.GroupName,
                CreatedAtUtc = e.CreatedAtUtc,
                LastUsedAtUtc = e.LastUsedAtUtc,
                Formats = formats.Select(f => new ExportFormatDto(f.FormatName, Convert.ToBase64String(f.Data))).ToArray()
            });
        }

        return new ExportManifest
        {
            FormatVersion = 1,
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

        foreach (var g in manifest.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Name) || existingGroups.ContainsKey(g.Name))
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
        var importedEntries = 0;
        var skippedDuplicates = 0;
        var importedImages = 0;

        foreach (var dto in manifest.Entries)
        {
            if (string.IsNullOrWhiteSpace(dto.ContentHash))
            {
                continue;
            }

            if (!existingHashes.Add(dto.ContentHash))
            {
                skippedDuplicates++;
                continue;
            }

            string? savedImagePath = dto.ImageFileName;
            if (dto.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(dto.ImageFileName))
            {
                var imgBytes = imageResolver?.Invoke(dto.ImageFileName);
                if (imgBytes is { Length: > 0 })
                {
                    savedImagePath = await _imageStorage.SavePngAsync(dto.ContentHash, imgBytes, ct).ConfigureAwait(false);
                    importedImages++;
                }
            }

            long? groupId = !string.IsNullOrWhiteSpace(dto.GroupName) && existingGroups.TryGetValue(dto.GroupName, out var gid)
                ? gid
                : null;

            var entry = new ClipboardEntry
            {
                ContentType = dto.ContentType,
                SemanticKind = dto.SemanticKind,
                ContentHash = dto.ContentHash,
                TextContent = dto.TextContent,
                PreviewText = dto.PreviewText ?? string.Empty,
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
                CreatedAtUtc = dto.CreatedAtUtc == default ? DateTimeOffset.UtcNow : dto.CreatedAtUtc,
                LastUsedAtUtc = dto.LastUsedAtUtc == default ? DateTimeOffset.UtcNow : dto.LastUsedAtUtc
            };

            var saved = await _repository.UpsertAsync(entry, ct).ConfigureAwait(false);
            if (dto.Formats is { Length: > 0 })
            {
                var formats = new List<ClipboardFormatData>(dto.Formats.Length);
                foreach (var fmt in dto.Formats)
                {
                    if (string.IsNullOrWhiteSpace(fmt.FormatName) || string.IsNullOrWhiteSpace(fmt.Base64Data))
                    {
                        continue;
                    }

                    try
                    {
                        formats.Add(new ClipboardFormatData(fmt.FormatName, Convert.FromBase64String(fmt.Base64Data)));
                    }
                    catch (FormatException)
                    {
                    }
                }

                if (formats.Count > 0)
                {
                    await _repository.SaveFormatsAsync(saved.Id, formats, ct).ConfigureAwait(false);
                }
            }

            importedEntries++;
        }

        return new DataImportResult(importedEntries, skippedDuplicates, importedGroups, importedImages);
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

    private sealed class ExportEntryDto
    {
        public ClipboardContentType ContentType { get; set; }
        public SemanticClipKind SemanticKind { get; set; }
        public string ContentHash { get; set; } = string.Empty;
        public string? TextContent { get; set; }
        public string? PreviewText { get; set; }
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
        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset LastUsedAtUtc { get; set; }
        public ExportFormatDto[]? Formats { get; set; }
    }
}
