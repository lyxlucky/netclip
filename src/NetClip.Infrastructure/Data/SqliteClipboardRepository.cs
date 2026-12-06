using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteClipboardRepository : IClipboardRepository
{
    private const string UnprotectedWhereClause =
        "is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0 AND (hotkey_gesture IS NULL OR hotkey_gesture = '')";

    private const string EntryColumns = """
        e.id, e.content_type, e.content_hash, e.text_content, e.preview_text,
        e.image_path, e.image_width, e.image_height, e.file_paths_json,
        e.byte_size, e.source_app, e.is_pinned, e.created_at_utc, e.last_used_at_utc,
        e.semantic_kind, e.paste_count, e.group_id, g.name, e.never_auto_delete,
        (SELECT GROUP_CONCAT(f.format_name, '|') FROM clipboard_formats f WHERE f.entry_id = e.id),
        e.hotkey_gesture, e.alias, e.is_from_lan, e.origin_device_name, e.origin_device_ip
        """;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteClipboardRepository> _logger;

    public SqliteClipboardRepository(
        SqliteConnectionFactory connectionFactory,
        ILogger<SqliteClipboardRepository>? logger = null)
    {
        _connectionFactory = connectionFactory;
        _logger = logger ?? NullLogger<SqliteClipboardRepository>.Instance;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct, _logger).ConfigureAwait(false);
    }

    public Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, CancellationToken ct = default)
        => UpsertAsync(entry, promoteOnDuplicate: true, ct);

    public async Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, bool promoteOnDuplicate, CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var filePathsJson = entry.FilePaths.Count > 0
            ? JsonSerializer.Serialize(entry.FilePaths)
            : null;
        var createdIso = entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture);
        var lastUsedIso = entry.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture);

        long id;
        try
        {
            long? existingId = null;
            if (promoteOnDuplicate)
            {
                await using var lookupCmd = conn.CreateCommand();
                lookupCmd.Transaction = tx;
                lookupCmd.CommandText = """
                    SELECT id
                    FROM clipboard_entries
                    WHERE content_hash = @content_hash
                    ORDER BY last_used_at_utc DESC, id DESC
                    LIMIT 1;
                    """;
                lookupCmd.Parameters.AddWithValue("@content_hash", entry.ContentHash);
                var found = await lookupCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (found is long foundId)
                {
                    existingId = foundId;
                }
            }

            if (existingId.HasValue)
            {
                await using var updateCmd = conn.CreateCommand();
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE clipboard_entries
                    SET created_at_utc = @created_at_utc,
                        last_used_at_utc = @last_used_at_utc,
                        alias = COALESCE(@alias, alias),
                        source_app = COALESCE(@source_app, source_app),
                        is_from_lan = CASE WHEN @is_from_lan = 1 THEN 1 ELSE 0 END,
                        origin_device_name = CASE WHEN @is_from_lan = 1 THEN COALESCE(@origin_device_name, origin_device_name) ELSE NULL END,
                        origin_device_ip = CASE WHEN @is_from_lan = 1 THEN COALESCE(@origin_device_ip, origin_device_ip) ELSE NULL END,
                        is_pinned = CASE WHEN @is_pinned = 1 THEN 1 ELSE is_pinned END,
                        group_id = COALESCE(group_id, @group_id),
                        never_auto_delete = CASE WHEN @never_auto_delete = 1 THEN 1 ELSE never_auto_delete END,
                        hotkey_gesture = COALESCE(hotkey_gesture, @hotkey_gesture)
                    WHERE id = @id;
                    """;
                updateCmd.Parameters.AddWithValue("@created_at_utc", createdIso);
                updateCmd.Parameters.AddWithValue("@last_used_at_utc", lastUsedIso);
                updateCmd.Parameters.AddWithValue("@alias", (object?)entry.Alias ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@source_app", (object?)entry.SourceApp ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@is_from_lan", entry.IsFromLan ? 1 : 0);
                updateCmd.Parameters.AddWithValue("@origin_device_name", (object?)entry.OriginDeviceName ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@origin_device_ip", (object?)entry.OriginDeviceIp ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@is_pinned", entry.IsPinned ? 1 : 0);
                updateCmd.Parameters.AddWithValue("@group_id", (object?)entry.GroupId ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@never_auto_delete", entry.NeverAutoDelete ? 1 : 0);
                updateCmd.Parameters.AddWithValue("@hotkey_gesture", (object?)entry.HotkeyGesture ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@id", existingId.Value);
                await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                id = existingId.Value;
            }
            else
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO clipboard_entries (
                        content_type, semantic_kind, content_hash, text_content, preview_text, alias,
                        image_path, image_width, image_height, file_paths_json,
                        byte_size, source_app, is_from_lan, origin_device_name, origin_device_ip,
                        is_pinned, never_auto_delete, hotkey_gesture, paste_count, group_id, created_at_utc, last_used_at_utc
                    )
                    VALUES (
                        @content_type, @semantic_kind, @content_hash, @text_content, @preview_text, @alias,
                        @image_path, @image_width, @image_height, @file_paths_json,
                        @byte_size, @source_app, @is_from_lan, @origin_device_name, @origin_device_ip,
                        @is_pinned, @never_auto_delete, @hotkey_gesture, @paste_count, @group_id, @created_at_utc, @last_used_at_utc
                    )
                    RETURNING id;
                    """;

                cmd.Parameters.AddWithValue("@content_type", (int)entry.ContentType);
                cmd.Parameters.AddWithValue("@semantic_kind", (int)entry.SemanticKind);
                cmd.Parameters.AddWithValue("@content_hash", entry.ContentHash);
                cmd.Parameters.AddWithValue("@text_content", (object?)entry.TextContent ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@preview_text", entry.PreviewText);
                cmd.Parameters.AddWithValue("@alias", (object?)entry.Alias ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_path", (object?)entry.ImagePath ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_width", (object?)entry.ImageWidth ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_height", (object?)entry.ImageHeight ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@file_paths_json", (object?)filePathsJson ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@byte_size", entry.ByteSize);
                cmd.Parameters.AddWithValue("@source_app", (object?)entry.SourceApp ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@is_from_lan", entry.IsFromLan ? 1 : 0);
                cmd.Parameters.AddWithValue("@origin_device_name", (object?)entry.OriginDeviceName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@origin_device_ip", (object?)entry.OriginDeviceIp ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@is_pinned", entry.IsPinned ? 1 : 0);
                cmd.Parameters.AddWithValue("@never_auto_delete", entry.NeverAutoDelete ? 1 : 0);
                cmd.Parameters.AddWithValue("@hotkey_gesture", (object?)entry.HotkeyGesture ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@paste_count", entry.PasteCount);
                cmd.Parameters.AddWithValue("@group_id", (object?)entry.GroupId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@created_at_utc", createdIso);
                cmd.Parameters.AddWithValue("@last_used_at_utc", lastUsedIso);

                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is not long returnedId)
                {
                    throw new InvalidOperationException("Failed to upsert clipboard entry.");
                }

                id = returnedId;
            }

            var saved = (await GetByIdInternalAsync(conn, tx, id, ct).ConfigureAwait(false))
                        ?? throw new InvalidOperationException("Upserted clipboard entry could not be loaded.");
            await tx.CommitAsync(ct).ConfigureAwait(false);
            _logger.ClipboardEntryUpserted(
                saved.Id,
                saved.ContentType.ToString(),
                promoteOnDuplicate,
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return saved;
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "Upsert", 0);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<int> ImportBatchAsync(
        IReadOnlyList<(ClipboardEntry Entry, IReadOnlyList<ClipboardFormatData> Formats)> items,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using var insertCmd = conn.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO clipboard_entries (
                    content_type, semantic_kind, content_hash, text_content, preview_text, alias,
                    image_path, image_width, image_height, file_paths_json,
                    byte_size, source_app, is_from_lan, origin_device_name, origin_device_ip,
                    is_pinned, never_auto_delete, hotkey_gesture, paste_count, group_id, created_at_utc, last_used_at_utc
                )
                VALUES (
                    @content_type, @semantic_kind, @content_hash, @text_content, @preview_text, @alias,
                    @image_path, @image_width, @image_height, @file_paths_json,
                    @byte_size, @source_app, @is_from_lan, @origin_device_name, @origin_device_ip,
                    @is_pinned, @never_auto_delete, @hotkey_gesture, @paste_count, @group_id, @created_at_utc, @last_used_at_utc
                )
                RETURNING id;
                """;

            var pContentType = insertCmd.Parameters.Add("@content_type", SqliteType.Integer);
            var pSemanticKind = insertCmd.Parameters.Add("@semantic_kind", SqliteType.Integer);
            var pContentHash = insertCmd.Parameters.Add("@content_hash", SqliteType.Text);
            var pTextContent = insertCmd.Parameters.Add("@text_content", SqliteType.Text);
            var pPreviewText = insertCmd.Parameters.Add("@preview_text", SqliteType.Text);
            var pAlias = insertCmd.Parameters.Add("@alias", SqliteType.Text);
            var pImagePath = insertCmd.Parameters.Add("@image_path", SqliteType.Text);
            var pImageWidth = insertCmd.Parameters.Add("@image_width", SqliteType.Integer);
            var pImageHeight = insertCmd.Parameters.Add("@image_height", SqliteType.Integer);
            var pFilePathsJson = insertCmd.Parameters.Add("@file_paths_json", SqliteType.Text);
            var pByteSize = insertCmd.Parameters.Add("@byte_size", SqliteType.Integer);
            var pSourceApp = insertCmd.Parameters.Add("@source_app", SqliteType.Text);
            var pIsFromLan = insertCmd.Parameters.Add("@is_from_lan", SqliteType.Integer);
            var pOriginDeviceName = insertCmd.Parameters.Add("@origin_device_name", SqliteType.Text);
            var pOriginDeviceIp = insertCmd.Parameters.Add("@origin_device_ip", SqliteType.Text);
            var pIsPinned = insertCmd.Parameters.Add("@is_pinned", SqliteType.Integer);
            var pNeverAutoDelete = insertCmd.Parameters.Add("@never_auto_delete", SqliteType.Integer);
            var pHotkeyGesture = insertCmd.Parameters.Add("@hotkey_gesture", SqliteType.Text);
            var pPasteCount = insertCmd.Parameters.Add("@paste_count", SqliteType.Integer);
            var pGroupId = insertCmd.Parameters.Add("@group_id", SqliteType.Integer);
            var pCreatedAt = insertCmd.Parameters.Add("@created_at_utc", SqliteType.Text);
            var pLastUsedAt = insertCmd.Parameters.Add("@last_used_at_utc", SqliteType.Text);

            await using var fmtCmd = conn.CreateCommand();
            fmtCmd.Transaction = tx;
            fmtCmd.CommandText = """
                INSERT INTO clipboard_formats (entry_id, format_name, data_blob)
                VALUES (@entry_id, @format_name, @data_blob)
                ON CONFLICT(entry_id, format_name) DO UPDATE SET
                    data_blob = excluded.data_blob;
                """;
            var pFmtEntryId = fmtCmd.Parameters.Add("@entry_id", SqliteType.Integer);
            var pFmtName = fmtCmd.Parameters.Add("@format_name", SqliteType.Text);
            var pFmtBlob = fmtCmd.Parameters.Add("@data_blob", SqliteType.Blob);

            var inserted = 0;
            foreach (var (entry, formats) in items)
            {
                ct.ThrowIfCancellationRequested();
                var filePathsJson = entry.FilePaths.Count > 0 ? JsonSerializer.Serialize(entry.FilePaths) : null;
                pContentType.Value = (int)entry.ContentType;
                pSemanticKind.Value = (int)entry.SemanticKind;
                pContentHash.Value = entry.ContentHash;
                pTextContent.Value = (object?)entry.TextContent ?? DBNull.Value;
                pPreviewText.Value = entry.PreviewText;
                pAlias.Value = (object?)entry.Alias ?? DBNull.Value;
                pImagePath.Value = (object?)entry.ImagePath ?? DBNull.Value;
                pImageWidth.Value = (object?)entry.ImageWidth ?? DBNull.Value;
                pImageHeight.Value = (object?)entry.ImageHeight ?? DBNull.Value;
                pFilePathsJson.Value = (object?)filePathsJson ?? DBNull.Value;
                pByteSize.Value = entry.ByteSize;
                pSourceApp.Value = (object?)entry.SourceApp ?? DBNull.Value;
                pIsFromLan.Value = entry.IsFromLan ? 1 : 0;
                pOriginDeviceName.Value = (object?)entry.OriginDeviceName ?? DBNull.Value;
                pOriginDeviceIp.Value = (object?)entry.OriginDeviceIp ?? DBNull.Value;
                pIsPinned.Value = entry.IsPinned ? 1 : 0;
                pNeverAutoDelete.Value = entry.NeverAutoDelete ? 1 : 0;
                pHotkeyGesture.Value = (object?)entry.HotkeyGesture ?? DBNull.Value;
                pPasteCount.Value = entry.PasteCount;
                pGroupId.Value = (object?)entry.GroupId ?? DBNull.Value;
                pCreatedAt.Value = entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture);
                pLastUsedAt.Value = entry.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture);

                var scalar = await insertCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is not long entryId)
                {
                    continue;
                }

                if (formats.Count > 0)
                {
                    foreach (var fmt in formats)
                    {
                        if (string.IsNullOrWhiteSpace(fmt.FormatName) || fmt.Data.Length == 0)
                        {
                            continue;
                        }

                        pFmtEntryId.Value = entryId;
                        pFmtName.Value = fmt.FormatName;
                        pFmtBlob.Value = fmt.Data;
                        await fmtCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }

                inserted++;
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return inserted;
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "ImportBatch", items.Count);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        var search = query.SearchText?.Trim();
        var hasSearch = !string.IsNullOrEmpty(search);
        var matchMode = query.MatchMode;
        var useFts = hasSearch && !query.CaseSensitive && matchMode == SearchMatchMode.Contains &&
                     !search!.Contains('\0') && HasAtLeastThreeRunes(search!);
        var useRegex = hasSearch && (matchMode == SearchMatchMode.Regex || (matchMode == SearchMatchMode.Wildcard && query.CaseSensitive));
        var useCaseSensitiveFilter = hasSearch && !useRegex && query.CaseSensitive;

        Regex? compiledRegex = null;
        if (useRegex)
        {
            var pattern = matchMode == SearchMatchMode.Wildcard
                ? SearchHighlightMatcher.WildcardToRegexPattern(search!)
                : search!;

            compiledRegex = TryCompileSearchRegex(pattern, query.CaseSensitive);
            if (compiledRegex is null)
            {
                return Array.Empty<ClipboardEntry>();
            }
        }

        var sql = new StringBuilder();
        sql.Append($"SELECT {EntryColumns} FROM clipboard_entries e LEFT JOIN clip_groups g ON g.id = e.group_id");

        if (useFts)
        {
            sql.Append(" INNER JOIN clipboard_entries_fts fts ON fts.rowid = e.id");
        }

        var conditions = new List<string>();
        if (query.ContentType.HasValue)
        {
            conditions.Add("e.content_type = @content_type");
            cmd.Parameters.AddWithValue("@content_type", (int)query.ContentType.Value);
        }

        if (query.SemanticKinds is { Count: > 0 })
        {
            var kindParams = new string[query.SemanticKinds.Count];
            for (var i = 0; i < query.SemanticKinds.Count; i++)
            {
                kindParams[i] = $"@sk{i}";
                cmd.Parameters.AddWithValue(kindParams[i], (int)query.SemanticKinds[i]);
            }

            conditions.Add($"e.semantic_kind IN ({string.Join(",", kindParams)})");
        }

        if (query.GroupId.HasValue)
        {
            conditions.Add("e.group_id = @group_id");
            cmd.Parameters.AddWithValue("@group_id", query.GroupId.Value);
        }

        if (query.PinnedOnly)
        {
            conditions.Add("e.is_pinned = 1");
        }

        if (query.FromLanOnly)
        {
            conditions.Add("e.is_from_lan = 1");
        }

        if (!string.IsNullOrWhiteSpace(query.SourceApp))
        {
            conditions.Add("LOWER(COALESCE(e.source_app, '')) = LOWER(@source_app)");
            cmd.Parameters.AddWithValue("@source_app", query.SourceApp.Trim());
        }

        if (query.SinceUtc.HasValue)
        {
            conditions.Add("e.last_used_at_utc >= @since_utc");
            cmd.Parameters.AddWithValue("@since_utc", query.SinceUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }

        if (query.RichFormatOnly)
        {
            conditions.Add("EXISTS (SELECT 1 FROM clipboard_formats f WHERE f.entry_id = e.id)");
        }

        if (query.HasHotkeyOnly)
        {
            conditions.Add("e.hotkey_gesture IS NOT NULL AND e.hotkey_gesture != ''");
        }

        if (hasSearch && !useRegex)
        {
            if (useFts)
            {
                conditions.Add("clipboard_entries_fts MATCH @fts_query");
                cmd.Parameters.AddWithValue("@fts_query", EscapeFtsPhrase(search!));
            }
            else
            {
                var likePattern = matchMode == SearchMatchMode.Wildcard
                    ? SearchHighlightMatcher.WildcardToLikePattern(search!)
                    : "%" + EscapeLike(search!) + "%";

                conditions.Add("""
                    (
                        COALESCE(e.text_content, '') LIKE @like_pattern ESCAPE '\'
                        OR e.preview_text LIKE @like_pattern ESCAPE '\'
                        OR COALESCE(e.alias, '') LIKE @like_pattern ESCAPE '\'
                        OR COALESCE(e.source_app, '') LIKE @like_pattern ESCAPE '\'
                        OR COALESCE(e.origin_device_name, '') LIKE @like_pattern ESCAPE '\'
                    )
                    """);
                cmd.Parameters.AddWithValue("@like_pattern", likePattern);
            }
        }

        if (conditions.Count > 0)
        {
            sql.Append(" WHERE ");
            sql.Append(string.Join(" AND ", conditions));
        }

        var pinnedPrefix = query.IgnorePinnedPriority ? string.Empty : "e.is_pinned DESC, ";
        var orderBy = query.SortOrder switch
        {
            ClipboardSortOrder.CreatedNewest => $" ORDER BY {pinnedPrefix}e.created_at_utc DESC, e.id DESC",
            ClipboardSortOrder.MostPasted => $" ORDER BY {pinnedPrefix}e.paste_count DESC, e.last_used_at_utc DESC, e.id DESC",
            _ => $" ORDER BY {pinnedPrefix}e.last_used_at_utc DESC, e.id DESC"
        };

        var limit = Math.Clamp(query.Limit, 1, 2000);
        var offset = Math.Max(0, query.Offset);

        if (useRegex || useCaseSensitiveFilter)
        {
            sql.Append(orderBy);
            sql.Append(';');
            cmd.CommandText = sql.ToString();

            var matched = new List<ClipboardEntry>();
            var skipped = 0;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var entry = ReadEntry(reader);
                var isMatch = useRegex
                    ? MatchesRegex(compiledRegex!, entry)
                    : MatchesCaseSensitive(search!, entry);
                if (!isMatch)
                {
                    continue;
                }

                if (skipped < offset)
                {
                    skipped++;
                    continue;
                }

                matched.Add(entry);
                if (matched.Count >= limit)
                {
                    break;
                }
            }

            return matched;
        }

        sql.Append(orderBy);
        sql.Append(" LIMIT @limit OFFSET @offset;");
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@offset", offset);
        cmd.CommandText = sql.ToString();

        var results = new List<ClipboardEntry>();
        await using var sqlReader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await sqlReader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(ReadEntry(sqlReader));
        }

        var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
        var modeName = useFts ? "FTS5" : (useRegex ? "Regex" : (useCaseSensitiveFilter ? "CaseSensitive" : (hasSearch ? "Like" : "Browse")));
        if (elapsedMs > InfrastructureLogEvents.SlowQueryThresholdMs)
        {
            _logger.ClipboardQuerySlow(modeName, hasSearch, limit, offset, results.Count, elapsedMs);
        }
        else
        {
            _logger.ClipboardQueryCompleted(modeName, hasSearch, limit, offset, results.Count, elapsedMs);
        }

        return results;
    }

    private static bool MatchesCaseSensitive(string search, ClipboardEntry entry)
    {
        return (!string.IsNullOrEmpty(entry.TextContent) && entry.TextContent.Contains(search, StringComparison.Ordinal)) ||
               (!string.IsNullOrEmpty(entry.PreviewText) && entry.PreviewText.Contains(search, StringComparison.Ordinal)) ||
               (!string.IsNullOrEmpty(entry.Alias) && entry.Alias.Contains(search, StringComparison.Ordinal)) ||
               (!string.IsNullOrEmpty(entry.SourceApp) && entry.SourceApp.Contains(search, StringComparison.Ordinal)) ||
               (!string.IsNullOrEmpty(entry.OriginDeviceName) && entry.OriginDeviceName.Contains(search, StringComparison.Ordinal));
    }

    private Regex? TryCompileSearchRegex(string pattern, bool caseSensitive)
    {
        var baseOptions = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new Regex(pattern, baseOptions | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250));
        }
        catch (NotSupportedException)
        {
            try
            {
                return new Regex(pattern, baseOptions, TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException ex)
            {
                _logger.ClipboardRegexSearchFallback(caseSensitive, pattern.Length, ex.Message);
                return null;
            }
        }
        catch (ArgumentException ex)
        {
            _logger.ClipboardRegexSearchFallback(caseSensitive, pattern.Length, ex.Message);
            return null;
        }
    }

    private bool MatchesRegex(Regex regex, ClipboardEntry entry)
    {
        try
        {
            if (!string.IsNullOrEmpty(entry.TextContent) && regex.IsMatch(entry.TextContent))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(entry.PreviewText) && regex.IsMatch(entry.PreviewText))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(entry.Alias) && regex.IsMatch(entry.Alias))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(entry.SourceApp) && regex.IsMatch(entry.SourceApp))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(entry.OriginDeviceName) && regex.IsMatch(entry.OriginDeviceName))
            {
                return true;
            }

            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            _logger.ClipboardRegexSearchTimeout(entry.Id);
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> GetTopSourceAppsAsync(int maxCount = 12, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT source_app
            FROM clipboard_entries
            WHERE source_app IS NOT NULL AND TRIM(source_app) != ''
            GROUP BY LOWER(TRIM(source_app))
            ORDER BY COUNT(*) DESC, MAX(last_used_at_utc) DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", Math.Clamp(maxCount, 1, 50));

        var apps = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var app = reader.GetString(0).Trim();
            if (!string.IsNullOrEmpty(app))
            {
                apps.Add(app);
            }
        }

        return apps;
    }

    public async Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        return await GetByIdInternalAsync(conn, null, id, ct).ConfigureAwait(false);
    }

    public async Task<ClipboardStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        var todayStartUtc = new DateTimeOffset(DateTime.Today, TimeZoneInfo.Local.GetUtcOffset(DateTime.Today))
            .ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);

        cmd.CommandText = """
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN content_type = 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN content_type = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN content_type = 2 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN is_pinned = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind IN (1, 2) THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind = 3 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind IN (0, 4, 6, 7) THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN created_at_utc >= @today_start THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN is_from_lan = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN content_type = 1 THEN byte_size ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind = 4 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind = 7 THEN 1 ELSE 0 END), 0)
            FROM clipboard_entries;
            """;
        cmd.Parameters.AddWithValue("@today_start", todayStartUtc);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return new ClipboardStats(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(9),
                reader.GetInt64(10),
                reader.GetInt32(11),
                reader.GetInt32(12));
        }

        return new ClipboardStats(0, 0, 0, 0, 0);
    }

    public async Task SetPinnedAsync(long id, bool isPinned, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clipboard_entries SET is_pinned = @is_pinned WHERE id = @id;";
        cmd.Parameters.AddWithValue("@is_pinned", isPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetNeverAutoDeleteAsync(long id, bool neverAutoDelete, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clipboard_entries SET never_auto_delete = @never_auto_delete WHERE id = @id;";
        cmd.Parameters.AddWithValue("@never_auto_delete", neverAutoDelete ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetHotkeyGestureAsync(long id, string? hotkeyGesture, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(hotkeyGesture))
            {
                // Ensure uniqueness across clip entries: clear the same gesture from any other entry
                await using var clearCmd = conn.CreateCommand();
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "UPDATE clipboard_entries SET hotkey_gesture = NULL WHERE LOWER(hotkey_gesture) = LOWER(@gesture) AND id != @id;";
                clearCmd.Parameters.AddWithValue("@gesture", hotkeyGesture);
                clearCmd.Parameters.AddWithValue("@id", id);
                await clearCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE clipboard_entries SET hotkey_gesture = @gesture WHERE id = @id;";
                cmd.Parameters.AddWithValue("@gesture", string.IsNullOrWhiteSpace(hotkeyGesture) ? DBNull.Value : hotkeyGesture);
                cmd.Parameters.AddWithValue("@id", id);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "SetHotkeyGesture", id);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<ClipboardEntry>> GetEntriesWithHotkeysAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {EntryColumns}
            FROM clipboard_entries e
            LEFT JOIN clip_groups g ON g.id = e.group_id
            WHERE e.hotkey_gesture IS NOT NULL AND e.hotkey_gesture != ''
            ORDER BY e.id ASC;
            """;

        var list = new List<ClipboardEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadEntry(reader));
        }

        return list;
    }

    public async Task SetGroupAsync(long id, long? groupId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clipboard_entries SET group_id = @group_id WHERE id = @id;";
        cmd.Parameters.AddWithValue("@group_id", (object?)groupId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task TouchLastUsedAsync(long id, DateTimeOffset usedAtUtc, bool incrementPasteCount = false, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = incrementPasteCount
            ? "UPDATE clipboard_entries SET last_used_at_utc = @ts, paste_count = paste_count + 1 WHERE id = @id;"
            : "UPDATE clipboard_entries SET last_used_at_utc = @ts WHERE id = @id;";
        cmd.Parameters.AddWithValue("@ts", usedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ClipboardEntry?> UpdateTextEntryAsync(
        long id,
        string newText,
        string newPreviewText,
        string newContentHash,
        SemanticClipKind newSemanticKind,
        long newByteSize,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var ts = updatedAtUtc.ToString("O", CultureInfo.InvariantCulture);

            long? conflictId = null;
            await using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.Transaction = tx;
                checkCmd.CommandText = "SELECT id FROM clipboard_entries WHERE content_hash = @hash AND id != @id LIMIT 1;";
                checkCmd.Parameters.AddWithValue("@hash", newContentHash);
                checkCmd.Parameters.AddWithValue("@id", id);
                var scalar = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is long existingId)
                {
                    conflictId = existingId;
                }
            }

            if (conflictId.HasValue)
            {
                var editedWasPinned = false;
                var editedNeverAutoDelete = false;
                long? editedGroupId = null;
                string? editedAlias = null;
                string? editedHotkey = null;
                var editedPasteCount = 0;
                var editedIsFromLan = false;
                string? editedOriginDeviceName = null;
                string? editedOriginDeviceIp = null;
                await using (var metaCmd = conn.CreateCommand())
                {
                    metaCmd.Transaction = tx;
                    metaCmd.CommandText = """
                        SELECT is_pinned, never_auto_delete, group_id, alias, hotkey_gesture, paste_count,
                               is_from_lan, origin_device_name, origin_device_ip
                        FROM clipboard_entries
                        WHERE id = @id;
                        """;
                    metaCmd.Parameters.AddWithValue("@id", id);
                    await using var reader = await metaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        editedWasPinned = reader.GetInt32(0) != 0;
                        editedNeverAutoDelete = reader.GetInt32(1) != 0;
                        editedGroupId = reader.IsDBNull(2) ? null : reader.GetInt64(2);
                        editedAlias = reader.IsDBNull(3) ? null : reader.GetString(3);
                        editedHotkey = reader.IsDBNull(4) ? null : reader.GetString(4);
                        editedPasteCount = reader.GetInt32(5);
                        editedIsFromLan = reader.GetInt32(6) != 0;
                        editedOriginDeviceName = reader.IsDBNull(7) ? null : reader.GetString(7);
                        editedOriginDeviceIp = reader.IsDBNull(8) ? null : reader.GetString(8);
                    }
                }

                await using (var deleteCmd = conn.CreateCommand())
                {
                    deleteCmd.Transaction = tx;
                    deleteCmd.CommandText = "DELETE FROM clipboard_entries WHERE id = @id;";
                    deleteCmd.Parameters.AddWithValue("@id", id);
                    await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (var mergeCmd = conn.CreateCommand())
                {
                    mergeCmd.Transaction = tx;
                    mergeCmd.CommandText = """
                        UPDATE clipboard_entries
                        SET last_used_at_utc = @ts,
                            is_pinned = CASE WHEN @pin = 1 THEN 1 ELSE is_pinned END,
                            never_auto_delete = CASE WHEN @never_del = 1 THEN 1 ELSE never_auto_delete END,
                            group_id = COALESCE(group_id, @group_id),
                            alias = COALESCE(alias, @alias),
                            hotkey_gesture = COALESCE(hotkey_gesture, @hotkey),
                            paste_count = paste_count + @paste_count,
                            is_from_lan = CASE WHEN @is_from_lan = 1 THEN 1 ELSE is_from_lan END,
                            origin_device_name = COALESCE(origin_device_name, @origin_device_name),
                            origin_device_ip = COALESCE(origin_device_ip, @origin_device_ip)
                        WHERE id = @conflict_id;
                        """;
                    mergeCmd.Parameters.AddWithValue("@ts", ts);
                    mergeCmd.Parameters.AddWithValue("@pin", editedWasPinned ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@never_del", editedNeverAutoDelete ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@group_id", (object?)editedGroupId ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@alias", (object?)editedAlias ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@hotkey", (object?)editedHotkey ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@paste_count", editedPasteCount);
                    mergeCmd.Parameters.AddWithValue("@is_from_lan", editedIsFromLan ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@origin_device_name", (object?)editedOriginDeviceName ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@origin_device_ip", (object?)editedOriginDeviceIp ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@conflict_id", conflictId.Value);
                    await mergeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var merged = await GetByIdInternalAsync(conn, tx, conflictId.Value, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return merged;
            }

            await using (var updateCmd = conn.CreateCommand())
            {
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE clipboard_entries
                    SET text_content = @text_content,
                        preview_text = @preview_text,
                        content_hash = @content_hash,
                        semantic_kind = @semantic_kind,
                        byte_size = @byte_size,
                        last_used_at_utc = @ts
                    WHERE id = @id;
                    """;
                updateCmd.Parameters.AddWithValue("@text_content", newText);
                updateCmd.Parameters.AddWithValue("@preview_text", newPreviewText);
                updateCmd.Parameters.AddWithValue("@content_hash", newContentHash);
                updateCmd.Parameters.AddWithValue("@semantic_kind", (int)newSemanticKind);
                updateCmd.Parameters.AddWithValue("@byte_size", newByteSize);
                updateCmd.Parameters.AddWithValue("@ts", ts);
                updateCmd.Parameters.AddWithValue("@id", id);
                await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            // Clear stale rich HTML/RTF payloads when plain text is edited manually
            await using (var clearFmtCmd = conn.CreateCommand())
            {
                clearFmtCmd.Transaction = tx;
                clearFmtCmd.CommandText = "DELETE FROM clipboard_formats WHERE entry_id = @id;";
                clearFmtCmd.Parameters.AddWithValue("@id", id);
                await clearFmtCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var updated = await GetByIdInternalAsync(conn, tx, id, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return updated;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ClipboardEntry?> UpdatePreviewTextAsync(long id, string newPreviewText, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE clipboard_entries SET preview_text = @preview_text WHERE id = @id;";
            cmd.Parameters.AddWithValue("@preview_text", newPreviewText);
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return await GetByIdInternalAsync(conn, null, id, ct).ConfigureAwait(false);
    }

    public async Task SetAliasAsync(long id, string? alias, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clipboard_entries SET alias = @alias WHERE id = @id;";
        cmd.Parameters.AddWithValue("@alias", string.IsNullOrWhiteSpace(alias) ? DBNull.Value : alias.Trim());
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ClipboardEntry?> UpdateFilePathsAsync(
        long id,
        IReadOnlyList<string> filePaths,
        string newPreviewText,
        string newContentHash,
        long newByteSize,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            long? conflictId = null;
            await using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.Transaction = tx;
                checkCmd.CommandText = "SELECT id FROM clipboard_entries WHERE content_hash = @hash AND id != @id LIMIT 1;";
                checkCmd.Parameters.AddWithValue("@hash", newContentHash);
                checkCmd.Parameters.AddWithValue("@id", id);
                var scalar = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is long existingId)
                {
                    conflictId = existingId;
                }
            }

            var ts = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            if (conflictId.HasValue)
            {
                var editedWasPinned = false;
                var editedNeverAutoDelete = false;
                long? editedGroupId = null;
                string? editedAlias = null;
                await using (var metaCmd = conn.CreateCommand())
                {
                    metaCmd.Transaction = tx;
                    metaCmd.CommandText = "SELECT is_pinned, never_auto_delete, group_id, alias FROM clipboard_entries WHERE id = @id;";
                    metaCmd.Parameters.AddWithValue("@id", id);
                    await using var reader = await metaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        editedWasPinned = reader.GetInt32(0) != 0;
                        editedNeverAutoDelete = reader.GetInt32(1) != 0;
                        editedGroupId = reader.IsDBNull(2) ? null : reader.GetInt64(2);
                        editedAlias = reader.IsDBNull(3) ? null : reader.GetString(3);
                    }
                }

                await using (var deleteCmd = conn.CreateCommand())
                {
                    deleteCmd.Transaction = tx;
                    deleteCmd.CommandText = "DELETE FROM clipboard_entries WHERE id = @id;";
                    deleteCmd.Parameters.AddWithValue("@id", id);
                    await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (var mergeCmd = conn.CreateCommand())
                {
                    mergeCmd.Transaction = tx;
                    mergeCmd.CommandText = """
                        UPDATE clipboard_entries
                        SET last_used_at_utc = @ts,
                            is_pinned = CASE WHEN @pin = 1 THEN 1 ELSE is_pinned END,
                            never_auto_delete = CASE WHEN @never_del = 1 THEN 1 ELSE never_auto_delete END,
                            group_id = COALESCE(group_id, @group_id),
                            alias = COALESCE(alias, @alias)
                        WHERE id = @conflict_id;
                        """;
                    mergeCmd.Parameters.AddWithValue("@ts", ts);
                    mergeCmd.Parameters.AddWithValue("@pin", editedWasPinned ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@never_del", editedNeverAutoDelete ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@group_id", (object?)editedGroupId ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@alias", (object?)editedAlias ?? DBNull.Value);
                    mergeCmd.Parameters.AddWithValue("@conflict_id", conflictId.Value);
                    await mergeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var merged = await GetByIdInternalAsync(conn, tx, conflictId.Value, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return merged;
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                var filePathsJson = filePaths.Count > 0 ? JsonSerializer.Serialize(filePaths) : null;
                var textContent = string.Join('\n', filePaths);
                cmd.CommandText = """
                    UPDATE clipboard_entries
                    SET file_paths_json = @file_paths_json,
                        text_content = @text_content,
                        preview_text = @preview_text,
                        content_hash = @content_hash,
                        byte_size = @byte_size,
                        last_used_at_utc = @ts
                    WHERE id = @id;
                    """;
                cmd.Parameters.AddWithValue("@file_paths_json", (object?)filePathsJson ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@text_content", textContent);
                cmd.Parameters.AddWithValue("@preview_text", newPreviewText);
                cmd.Parameters.AddWithValue("@content_hash", newContentHash);
                cmd.Parameters.AddWithValue("@byte_size", newByteSize);
                cmd.Parameters.AddWithValue("@ts", ts);
                cmd.Parameters.AddWithValue("@id", id);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var updated = await GetByIdInternalAsync(conn, tx, id, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return updated;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<string?> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clipboard_entries WHERE id = @id RETURNING image_path;";
        cmd.Parameters.AddWithValue("@id", id);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is DBNull or null ? null : (string)result;
    }

    public async Task<ClipboardEntry> RestoreAsync(
        ClipboardEntry entry,
        IReadOnlyList<ClipboardFormatData> formats,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            long? effectiveGroupId = entry.GroupId;
            if (effectiveGroupId.HasValue)
            {
                await using var grpCmd = conn.CreateCommand();
                grpCmd.Transaction = tx;
                grpCmd.CommandText = "SELECT EXISTS(SELECT 1 FROM clip_groups WHERE id = @gid);";
                grpCmd.Parameters.AddWithValue("@gid", effectiveGroupId.Value);
                var exists = await grpCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (exists is not long v || v == 0)
                {
                    effectiveGroupId = null;
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.HotkeyGesture))
            {
                await using var clearHotkeyCmd = conn.CreateCommand();
                clearHotkeyCmd.Transaction = tx;
                clearHotkeyCmd.CommandText = "UPDATE clipboard_entries SET hotkey_gesture = NULL WHERE LOWER(hotkey_gesture) = LOWER(@gesture);";
                clearHotkeyCmd.Parameters.AddWithValue("@gesture", entry.HotkeyGesture);
                await clearHotkeyCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var filePathsJson = entry.FilePaths.Count > 0
                ? JsonSerializer.Serialize(entry.FilePaths)
                : null;

            long restoredId;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO clipboard_entries (
                        content_type, semantic_kind, content_hash, text_content, preview_text, alias,
                        image_path, image_width, image_height, file_paths_json,
                        byte_size, source_app, is_pinned, never_auto_delete, hotkey_gesture, paste_count, group_id,
                        is_from_lan, origin_device_name, origin_device_ip, created_at_utc, last_used_at_utc
                    )
                    VALUES (
                        @content_type, @semantic_kind, @content_hash, @text_content, @preview_text, @alias,
                        @image_path, @image_width, @image_height, @file_paths_json,
                        @byte_size, @source_app, @is_pinned, @never_auto_delete, @hotkey_gesture, @paste_count, @group_id,
                        @is_from_lan, @origin_device_name, @origin_device_ip, @created_at_utc, @last_used_at_utc
                    )
                    RETURNING id;
                    """;

                cmd.Parameters.AddWithValue("@content_type", (int)entry.ContentType);
                cmd.Parameters.AddWithValue("@semantic_kind", (int)entry.SemanticKind);
                cmd.Parameters.AddWithValue("@content_hash", entry.ContentHash);
                cmd.Parameters.AddWithValue("@text_content", (object?)entry.TextContent ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@preview_text", entry.PreviewText);
                cmd.Parameters.AddWithValue("@alias", (object?)entry.Alias ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_path", (object?)entry.ImagePath ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_width", (object?)entry.ImageWidth ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@image_height", (object?)entry.ImageHeight ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@file_paths_json", (object?)filePathsJson ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@byte_size", entry.ByteSize);
                cmd.Parameters.AddWithValue("@source_app", (object?)entry.SourceApp ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@is_pinned", entry.IsPinned ? 1 : 0);
                cmd.Parameters.AddWithValue("@never_auto_delete", entry.NeverAutoDelete ? 1 : 0);
                cmd.Parameters.AddWithValue("@hotkey_gesture", (object?)entry.HotkeyGesture ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@paste_count", entry.PasteCount);
                cmd.Parameters.AddWithValue("@group_id", (object?)effectiveGroupId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@is_from_lan", entry.IsFromLan ? 1 : 0);
                cmd.Parameters.AddWithValue("@origin_device_name", (object?)entry.OriginDeviceName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@origin_device_ip", (object?)entry.OriginDeviceIp ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@created_at_utc", entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@last_used_at_utc", entry.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture));

                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is not long id)
                {
                    throw new InvalidOperationException("Failed to restore clipboard entry.");
                }

                restoredId = id;
            }

            if (formats.Count > 0)
            {
                foreach (var format in formats)
                {
                    if (string.IsNullOrWhiteSpace(format.FormatName) || format.Data.Length == 0)
                    {
                        continue;
                    }

                    await using var fmtCmd = conn.CreateCommand();
                    fmtCmd.Transaction = tx;
                    fmtCmd.CommandText = """
                        INSERT INTO clipboard_formats (entry_id, format_name, data_blob)
                        VALUES (@entry_id, @format_name, @data_blob)
                        ON CONFLICT(entry_id, format_name) DO UPDATE SET
                            data_blob = excluded.data_blob;
                        """;
                    fmtCmd.Parameters.AddWithValue("@entry_id", restoredId);
                    fmtCmd.Parameters.AddWithValue("@format_name", format.FormatName);
                    fmtCmd.Parameters.AddWithValue("@data_blob", format.Data);
                    await fmtCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            var restored = (await GetByIdInternalAsync(conn, tx, restoredId, ct).ConfigureAwait(false))
                           ?? throw new InvalidOperationException("Restored clipboard entry could not be loaded.");
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return restored;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> GetUnprotectedCountAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM clipboard_entries WHERE {UnprotectedWhereClause};";
        var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is long count ? (int)count : 0;
    }

    public async Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> ClearUnpinnedAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var imagePaths = new List<string>();
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.Transaction = tx;
                selectCmd.CommandText = $"""
                    SELECT image_path
                    FROM clipboard_entries
                    WHERE {UnprotectedWhereClause} AND image_path IS NOT NULL;
                    """;
                await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    imagePaths.Add(reader.GetString(0));
                }
            }

            int deletedCount;
            await using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.Transaction = tx;
                deleteCmd.CommandText = $"""
                    DELETE FROM clipboard_entries
                    WHERE {UnprotectedWhereClause};
                    """;
                deletedCount = await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            _logger.SqliteCleanupCompleted("ClearUnpinned", deletedCount, imagePaths.Count, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return (deletedCount, imagePaths);
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "ClearUnpinned", 0);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> PruneExpiredAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var cutoff = olderThanUtc.ToString("O", CultureInfo.InvariantCulture);
            var imagePaths = new List<string>();
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.Transaction = tx;
                selectCmd.CommandText = $"""
                    SELECT image_path
                    FROM clipboard_entries
                    WHERE {UnprotectedWhereClause} AND last_used_at_utc < @cutoff AND image_path IS NOT NULL;
                    """;
                selectCmd.Parameters.AddWithValue("@cutoff", cutoff);
                await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    imagePaths.Add(reader.GetString(0));
                }
            }

            int deletedCount;
            await using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.Transaction = tx;
                deleteCmd.CommandText = $"""
                    DELETE FROM clipboard_entries
                    WHERE {UnprotectedWhereClause} AND last_used_at_utc < @cutoff;
                    """;
                deleteCmd.Parameters.AddWithValue("@cutoff", cutoff);
                deletedCount = await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            if (deletedCount > 0)
            {
                _logger.SqliteCleanupCompleted("PruneExpired", deletedCount, imagePaths.Count, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }

            return (deletedCount, imagePaths);
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "PruneExpired", 0);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> PruneOverflowAsync(int maxUnpinnedItems, CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var imagePaths = new List<string>();
            var deletedCount = 0;

            await using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.Transaction = tx;
                deleteCmd.CommandText = $"""
                    DELETE FROM clipboard_entries
                    WHERE id IN (
                        SELECT id
                        FROM clipboard_entries
                        WHERE {UnprotectedWhereClause}
                        ORDER BY last_used_at_utc DESC, id DESC
                        LIMIT -1 OFFSET @keep
                    )
                    RETURNING image_path;
                    """;
                deleteCmd.Parameters.AddWithValue("@keep", Math.Max(0, maxUnpinnedItems));

                await using var reader = await deleteCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    deletedCount++;
                    if (!reader.IsDBNull(0))
                    {
                        imagePaths.Add(reader.GetString(0));
                    }
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            if (deletedCount > 0)
            {
                _logger.SqliteCleanupCompleted("PruneOverflow", deletedCount, imagePaths.Count, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }

            return imagePaths;
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "PruneOverflow", 0);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> IsImageReferencedAsync(string imagePath, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM clipboard_entries WHERE image_path = @path);";
        cmd.Parameters.AddWithValue("@path", imagePath);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is long v && v != 0;
    }

    public async Task<IReadOnlySet<string>> GetReferencedImagePathsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT image_path FROM clipboard_entries WHERE image_path IS NOT NULL AND image_path != '';";

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var raw = reader.GetString(0);
            var fileName = Path.GetFileName(raw);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                set.Add(fileName);
            }
        }

        return set;
    }

    public async Task<IReadOnlyList<CopyBufferItem>> GetCopyBuffersAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT slot, text_content, preview_text, updated_at_utc FROM copy_buffers ORDER BY slot ASC;";

        var bySlot = new Dictionary<int, CopyBufferItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var slot = reader.GetInt32(0);
            bySlot[slot] = new CopyBufferItem
            {
                Slot = slot,
                TextContent = reader.GetString(1),
                PreviewText = reader.GetString(2),
                UpdatedAtUtc = DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            };
        }

        var result = new List<CopyBufferItem>(3);
        for (var slot = 1; slot <= 3; slot++)
        {
            result.Add(bySlot.TryGetValue(slot, out var existing)
                ? existing
                : new CopyBufferItem { Slot = slot });
        }

        return result;
    }

    public async Task<CopyBufferItem> SaveCopyBufferAsync(int slot, string textContent, string previewText, DateTimeOffset updatedAtUtc, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO copy_buffers (slot, text_content, preview_text, updated_at_utc)
            VALUES (@slot, @text_content, @preview_text, @updated_at_utc)
            ON CONFLICT(slot) DO UPDATE SET
                text_content = excluded.text_content,
                preview_text = excluded.preview_text,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("@slot", slot);
        cmd.Parameters.AddWithValue("@text_content", textContent);
        cmd.Parameters.AddWithValue("@preview_text", previewText);
        cmd.Parameters.AddWithValue("@updated_at_utc", updatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return new CopyBufferItem
        {
            Slot = slot,
            TextContent = textContent,
            PreviewText = previewText,
            UpdatedAtUtc = updatedAtUtc
        };
    }

    public async Task ClearCopyBufferAsync(int slot, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM copy_buffers WHERE slot = @slot;";
        cmd.Parameters.AddWithValue("@slot", slot);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<DatabaseMaintenanceResult> VacuumAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        var before = await GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
        // Drain pooled idle connections so wal_checkpoint(TRUNCATE) and VACUUM can reclaim WAL cleanly
        SqliteConnection.ClearAllPools();
        await using (var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false))
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA wal_checkpoint(TRUNCATE);
                VACUUM;
                PRAGMA wal_checkpoint(TRUNCATE);
                """;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
        var after = await GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
        _logger.SqliteVacuumCompleted(before, after, Math.Max(0, before - after), Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
        return new DatabaseMaintenanceResult(before, after);
    }

    public Task<long> GetDatabaseSizeBytesAsync(CancellationToken ct = default)
    {
        long total = 0;
        var basePath = _connectionFactory.DatabasePath;
        if (File.Exists(basePath)) total += new FileInfo(basePath).Length;
        if (File.Exists(basePath + "-wal")) total += new FileInfo(basePath + "-wal").Length;
        if (File.Exists(basePath + "-shm")) total += new FileInfo(basePath + "-shm").Length;
        return Task.FromResult(total);
    }

    public async Task SaveFormatsAsync(long entryId, IReadOnlyList<ClipboardFormatData> formats, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using (var clearCmd = conn.CreateCommand())
            {
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "DELETE FROM clipboard_formats WHERE entry_id = @entry_id;";
                clearCmd.Parameters.AddWithValue("@entry_id", entryId);
                await clearCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (var format in formats)
            {
                if (string.IsNullOrWhiteSpace(format.FormatName) || format.Data.Length == 0)
                {
                    continue;
                }

                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO clipboard_formats (entry_id, format_name, data_blob)
                    VALUES (@entry_id, @format_name, @data_blob)
                    ON CONFLICT(entry_id, format_name) DO UPDATE SET
                        data_blob = excluded.data_blob;
                    """;
                cmd.Parameters.AddWithValue("@entry_id", entryId);
                cmd.Parameters.AddWithValue("@format_name", format.FormatName);
                cmd.Parameters.AddWithValue("@data_blob", format.Data);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.SqliteTransactionRolledBack(ex, "SaveFormats", entryId);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<ClipboardFormatData>> GetFormatsAsync(long entryId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT format_name, data_blob
            FROM clipboard_formats
            WHERE entry_id = @entry_id
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("@entry_id", entryId);

        var list = new List<ClipboardFormatData>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = reader.GetString(0);
            var blob = (byte[])reader[1];
            list.Add(new ClipboardFormatData(name, blob));
        }

        return list;
    }

    public async Task<IReadOnlyList<ClipGroup>> GetGroupsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                g.id, g.name, g.description, g.icon_key, g.accent_kind, g.created_at_utc,
                (SELECT COUNT(*) FROM clipboard_entries e WHERE e.group_id = g.id) AS entry_count,
                (SELECT COUNT(*) FROM auto_rules r WHERE r.target_group_id = g.id AND r.is_enabled = 1) AS active_rules,
                (SELECT condition_type FROM auto_rules r WHERE r.target_group_id = g.id AND r.is_enabled = 1 ORDER BY r.priority ASC LIMIT 1) AS first_rule_type
            FROM clip_groups g
            ORDER BY g.id ASC;
            """;

        var list = new List<ClipGroup>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var activeRules = reader.GetInt32(7);
            var ruleLabel = Loc.T(LKeys.Core_Group_ManualRuleLabel);
            if (activeRules > 0)
            {
                var condType = reader.IsDBNull(8) ? -1 : reader.GetInt32(8);
                ruleLabel = condType switch
                {
                    (int)AutoRuleConditionType.Regex => Loc.T(LKeys.Core_Group_RegexRuleLabel),
                    (int)AutoRuleConditionType.Json => Loc.T(LKeys.Core_Group_AutoRuleEnabledLabel),
                    (int)AutoRuleConditionType.UrlContains => Loc.T(LKeys.Core_Group_UrlRuleLabel),
                    _ => Loc.T(LKeys.Core_Group_AutoRuleEnabledLabel)
                };
            }

            list.Add(new ClipGroup
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Description = reader.GetString(2),
                IconKey = reader.GetString(3),
                AccentKind = reader.GetString(4),
                CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                EntryCount = reader.GetInt32(6),
                HasEnabledAutoRule = activeRules > 0,
                RuleSummaryLabel = ruleLabel
            });
        }

        return list;
    }

    public async Task<ClipGroup> CreateGroupAsync(string name, string description, string iconKey, string accentKind, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clip_groups (name, description, icon_key, accent_kind, created_at_utc)
            VALUES (@name, @desc, @icon, @accent, @now)
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@desc", description);
        cmd.Parameters.AddWithValue("@icon", iconKey);
        cmd.Parameters.AddWithValue("@accent", accentKind);
        cmd.Parameters.AddWithValue("@now", now.ToString("O", CultureInfo.InvariantCulture));
        var id = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);

        return new ClipGroup
        {
            Id = id,
            Name = name,
            Description = description,
            IconKey = iconKey,
            AccentKind = accentKind,
            CreatedAtUtc = now,
            EntryCount = 0,
            HasEnabledAutoRule = false,
            RuleSummaryLabel = Loc.T(LKeys.Core_Group_ManualRuleLabel)
        };
    }

    public async Task RenameGroupAsync(long groupId, string newName, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clip_groups SET name = @name WHERE id = @id;";
        cmd.Parameters.AddWithValue("@name", newName.Trim());
        cmd.Parameters.AddWithValue("@id", groupId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteGroupAsync(long groupId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clip_groups WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", groupId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AutoRule>> GetAutoRulesAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.id, r.name, r.condition_type, r.pattern, r.source_app_filter,
                   r.target_group_id, g.name, r.is_enabled, r.priority
            FROM auto_rules r
            INNER JOIN clip_groups g ON g.id = r.target_group_id
            ORDER BY r.priority ASC, r.id ASC;
            """;

        var list = new List<AutoRule>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new AutoRule
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                ConditionType = (AutoRuleConditionType)reader.GetInt32(2),
                Pattern = reader.GetString(3),
                SourceAppFilter = reader.IsDBNull(4) ? null : reader.GetString(4),
                TargetGroupId = reader.GetInt64(5),
                TargetGroupName = reader.GetString(6),
                IsEnabled = reader.GetInt32(7) != 0,
                Priority = reader.GetInt32(8)
            });
        }

        return list;
    }

    public async Task<AutoRule> CreateAutoRuleAsync(AutoRule rule, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO auto_rules (name, condition_type, pattern, source_app_filter, target_group_id, is_enabled, priority)
            VALUES (@name, @cond, @pattern, @app, @group_id, @enabled, @priority)
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("@name", rule.Name);
        cmd.Parameters.AddWithValue("@cond", (int)rule.ConditionType);
        cmd.Parameters.AddWithValue("@pattern", rule.Pattern);
        cmd.Parameters.AddWithValue("@app", (object?)rule.SourceAppFilter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@group_id", rule.TargetGroupId);
        cmd.Parameters.AddWithValue("@enabled", rule.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@priority", rule.Priority);
        var id = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);

        return rule with { Id = id };
    }

    public async Task UpdateAutoRuleAsync(AutoRule rule, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE auto_rules
            SET name = @name,
                condition_type = @cond,
                pattern = @pattern,
                source_app_filter = @app,
                target_group_id = @group_id,
                is_enabled = @enabled,
                priority = @priority
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@name", rule.Name);
        cmd.Parameters.AddWithValue("@cond", (int)rule.ConditionType);
        cmd.Parameters.AddWithValue("@pattern", rule.Pattern);
        cmd.Parameters.AddWithValue("@app", (object?)rule.SourceAppFilter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@group_id", rule.TargetGroupId);
        cmd.Parameters.AddWithValue("@enabled", rule.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@priority", rule.Priority);
        cmd.Parameters.AddWithValue("@id", rule.Id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetAutoRuleEnabledAsync(long ruleId, bool isEnabled, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE auto_rules SET is_enabled = @enabled WHERE id = @id;";
        cmd.Parameters.AddWithValue("@enabled", isEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", ruleId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAutoRuleAsync(long ruleId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM auto_rules WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", ruleId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<ClipboardEntry?> GetByIdInternalAsync(SqliteConnection conn, SqliteTransaction? tx, long id, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {EntryColumns} FROM clipboard_entries e LEFT JOIN clip_groups g ON g.id = e.group_id WHERE e.id = @id;";
        cmd.Parameters.AddWithValue("@id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadEntry(reader) : null;
    }

    private static ClipboardEntry ReadEntry(SqliteDataReader reader)
    {
        var filePathsJson = reader.IsDBNull(8) ? null : reader.GetString(8);
        IReadOnlyList<string> filePaths = Array.Empty<string>();
        if (!string.IsNullOrWhiteSpace(filePathsJson))
        {
            try
            {
                filePaths = JsonSerializer.Deserialize<string[]>(filePathsJson) ?? Array.Empty<string>();
            }
            catch (JsonException)
            {
                filePaths = Array.Empty<string>();
            }
        }

        var formatsConcat = reader.IsDBNull(19) ? null : reader.GetString(19);
        IReadOnlyList<string> availableFormats = string.IsNullOrWhiteSpace(formatsConcat)
            ? Array.Empty<string>()
            : formatsConcat.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new ClipboardEntry
        {
            Id = reader.GetInt64(0),
            ContentType = (ClipboardContentType)reader.GetInt32(1),
            ContentHash = reader.GetString(2),
            TextContent = reader.IsDBNull(3) ? null : reader.GetString(3),
            PreviewText = reader.GetString(4),
            ImagePath = reader.IsDBNull(5) ? null : reader.GetString(5),
            ImageWidth = reader.IsDBNull(6) ? null : reader.GetInt32(6),
            ImageHeight = reader.IsDBNull(7) ? null : reader.GetInt32(7),
            FilePaths = filePaths,
            AvailableFormats = availableFormats,
            ByteSize = reader.GetInt64(9),
            SourceApp = reader.IsDBNull(10) ? null : reader.GetString(10),
            IsPinned = reader.GetInt32(11) != 0,
            CreatedAtUtc = ParseIsoTimestampSafe(reader.IsDBNull(12) ? null : reader.GetString(12)),
            LastUsedAtUtc = ParseIsoTimestampSafe(reader.IsDBNull(13) ? null : reader.GetString(13)),
            SemanticKind = (SemanticClipKind)reader.GetInt32(14),
            PasteCount = reader.GetInt32(15),
            GroupId = reader.IsDBNull(16) ? null : reader.GetInt64(16),
            GroupName = reader.IsDBNull(17) ? null : reader.GetString(17),
            NeverAutoDelete = reader.GetInt32(18) != 0,
            HotkeyGesture = reader.IsDBNull(20) ? null : reader.GetString(20),
            Alias = reader.IsDBNull(21) ? null : reader.GetString(21),
            IsFromLan = reader.GetInt32(22) != 0,
            OriginDeviceName = reader.IsDBNull(23) ? null : reader.GetString(23),
            OriginDeviceIp = reader.IsDBNull(24) ? null : reader.GetString(24)
        };
    }

    private static bool HasAtLeastThreeRunes(string input)
    {
        var count = 0;
        foreach (var _ in input.EnumerateRunes())
        {
            if (++count >= 3)
            {
                return true;
            }
        }

        return false;
    }

    private static DateTimeOffset ParseIsoTimestampSafe(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            return parsed;
        }

        return DateTimeOffset.UtcNow;
    }

    private static string EscapeFtsPhrase(string input)
    {
        var safe = input.Replace("\0", string.Empty, StringComparison.Ordinal);
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string EscapeLike(string input)
    {
        return input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }
}
