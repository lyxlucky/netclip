using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteClipboardRepository : IClipboardRepository
{
    private const string EntryColumns = """
        e.id, e.content_type, e.content_hash, e.text_content, e.preview_text,
        e.image_path, e.image_width, e.image_height, e.file_paths_json,
        e.byte_size, e.source_app, e.is_pinned, e.created_at_utc, e.last_used_at_utc,
        e.semantic_kind, e.paste_count, e.group_id, g.name, e.never_auto_delete,
        (SELECT GROUP_CONCAT(f.format_name, '|') FROM clipboard_formats f WHERE f.entry_id = e.id)
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteClipboardRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct).ConfigureAwait(false);
    }

    public async Task<ClipboardEntry> UpsertAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);

        var filePathsJson = entry.FilePaths.Count > 0
            ? JsonSerializer.Serialize(entry.FilePaths)
            : null;

        long id;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO clipboard_entries (
                    content_type, semantic_kind, content_hash, text_content, preview_text,
                    image_path, image_width, image_height, file_paths_json,
                    byte_size, source_app, is_pinned, never_auto_delete, paste_count, group_id, created_at_utc, last_used_at_utc
                )
                VALUES (
                    @content_type, @semantic_kind, @content_hash, @text_content, @preview_text,
                    @image_path, @image_width, @image_height, @file_paths_json,
                    @byte_size, @source_app, @is_pinned, @never_auto_delete, @paste_count, @group_id, @created_at_utc, @last_used_at_utc
                )
                ON CONFLICT(content_hash) DO UPDATE SET
                    last_used_at_utc = excluded.last_used_at_utc,
                    source_app = COALESCE(excluded.source_app, clipboard_entries.source_app),
                    group_id = COALESCE(clipboard_entries.group_id, excluded.group_id),
                    never_auto_delete = CASE WHEN excluded.never_auto_delete = 1 THEN 1 ELSE clipboard_entries.never_auto_delete END
                RETURNING id;
                """;

            cmd.Parameters.AddWithValue("@content_type", (int)entry.ContentType);
            cmd.Parameters.AddWithValue("@semantic_kind", (int)entry.SemanticKind);
            cmd.Parameters.AddWithValue("@content_hash", entry.ContentHash);
            cmd.Parameters.AddWithValue("@text_content", (object?)entry.TextContent ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@preview_text", entry.PreviewText);
            cmd.Parameters.AddWithValue("@image_path", (object?)entry.ImagePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@image_width", (object?)entry.ImageWidth ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@image_height", (object?)entry.ImageHeight ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@file_paths_json", (object?)filePathsJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@byte_size", entry.ByteSize);
            cmd.Parameters.AddWithValue("@source_app", (object?)entry.SourceApp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@is_pinned", entry.IsPinned ? 1 : 0);
            cmd.Parameters.AddWithValue("@never_auto_delete", entry.NeverAutoDelete ? 1 : 0);
            cmd.Parameters.AddWithValue("@paste_count", entry.PasteCount);
            cmd.Parameters.AddWithValue("@group_id", (object?)entry.GroupId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@created_at_utc", entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@last_used_at_utc", entry.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture));

            var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (scalar is not long returnedId)
            {
                throw new InvalidOperationException("Failed to upsert clipboard entry.");
            }

            id = returnedId;
        }

        return (await GetByIdInternalAsync(conn, null, id, ct).ConfigureAwait(false))
               ?? throw new InvalidOperationException("Upserted clipboard entry could not be loaded.");
    }

    public async Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        var search = query.SearchText?.Trim();
        var hasSearch = !string.IsNullOrEmpty(search);
        var matchMode = query.MatchMode;
        var useFts = hasSearch && matchMode == SearchMatchMode.Contains && search!.Length >= 3;
        var useRegex = hasSearch && matchMode == SearchMatchMode.Regex;

        Regex? compiledRegex = null;
        if (useRegex)
        {
            try
            {
                compiledRegex = new Regex(
                    search!,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException)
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
                        OR COALESCE(e.source_app, '') LIKE @like_pattern ESCAPE '\'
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

        var limit = Math.Clamp(query.Limit, 1, 2000);
        var offset = Math.Max(0, query.Offset);

        if (useRegex)
        {
            sql.Append(" ORDER BY e.is_pinned DESC, e.last_used_at_utc DESC, e.id DESC;");
            cmd.CommandText = sql.ToString();

            var matched = new List<ClipboardEntry>();
            var skipped = 0;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var entry = ReadEntry(reader);
                if (!MatchesRegex(compiledRegex!, entry))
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

        sql.Append(" ORDER BY e.is_pinned DESC, e.last_used_at_utc DESC, e.id DESC LIMIT @limit OFFSET @offset;");
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@offset", offset);
        cmd.CommandText = sql.ToString();

        var results = new List<ClipboardEntry>();
        await using var sqlReader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await sqlReader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(ReadEntry(sqlReader));
        }

        return results;
    }

    private static bool MatchesRegex(Regex regex, ClipboardEntry entry)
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

            if (!string.IsNullOrEmpty(entry.SourceApp) && regex.IsMatch(entry.SourceApp))
            {
                return true;
            }

            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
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
        cmd.CommandText = """
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN content_type = 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN content_type = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN content_type = 2 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN is_pinned = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind IN (1, 2) THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind = 3 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN semantic_kind IN (0, 4, 6) THEN 1 ELSE 0 END), 0)
            FROM clipboard_entries;
            """;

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
                reader.GetInt32(7));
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
                await using (var metaCmd = conn.CreateCommand())
                {
                    metaCmd.Transaction = tx;
                    metaCmd.CommandText = "SELECT is_pinned, never_auto_delete, group_id FROM clipboard_entries WHERE id = @id;";
                    metaCmd.Parameters.AddWithValue("@id", id);
                    await using var reader = await metaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        editedWasPinned = reader.GetInt32(0) != 0;
                        editedNeverAutoDelete = reader.GetInt32(1) != 0;
                        editedGroupId = reader.IsDBNull(2) ? null : reader.GetInt64(2);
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
                            group_id = COALESCE(group_id, @group_id)
                        WHERE id = @conflict_id;
                        """;
                    mergeCmd.Parameters.AddWithValue("@ts", ts);
                    mergeCmd.Parameters.AddWithValue("@pin", editedWasPinned ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@never_del", editedNeverAutoDelete ? 1 : 0);
                    mergeCmd.Parameters.AddWithValue("@group_id", (object?)editedGroupId ?? DBNull.Value);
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
            await tx.RollbackAsync(ct).ConfigureAwait(false);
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

    public async Task<string?> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clipboard_entries WHERE id = @id RETURNING image_path;";
        cmd.Parameters.AddWithValue("@id", id);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is DBNull or null ? null : (string)result;
    }

    public async Task<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)> ClearUnpinnedAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var imagePaths = new List<string>();
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.Transaction = tx;
                selectCmd.CommandText = """
                    SELECT image_path
                    FROM clipboard_entries
                    WHERE is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0 AND image_path IS NOT NULL;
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
                deleteCmd.CommandText = """
                    DELETE FROM clipboard_entries
                    WHERE is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0;
                    """;
                deletedCount = await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return (deletedCount, imagePaths);
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> PruneOverflowAsync(int maxUnpinnedItems, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var idsToDelete = new List<long>();
            var imagePaths = new List<string>();

            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.Transaction = tx;
                selectCmd.CommandText = """
                    SELECT id, image_path
                    FROM clipboard_entries
                    WHERE is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0
                    ORDER BY last_used_at_utc DESC, id DESC
                    LIMIT -1 OFFSET @keep;
                    """;
                selectCmd.Parameters.AddWithValue("@keep", Math.Max(0, maxUnpinnedItems));

                await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    idsToDelete.Add(reader.GetInt64(0));
                    if (!reader.IsDBNull(1))
                    {
                        imagePaths.Add(reader.GetString(1));
                    }
                }
            }

            if (idsToDelete.Count > 0)
            {
                await using var deleteCmd = conn.CreateCommand();
                deleteCmd.Transaction = tx;
                var paramNames = new string[idsToDelete.Count];
                for (var i = 0; i < idsToDelete.Count; i++)
                {
                    paramNames[i] = $"@id{i}";
                    deleteCmd.Parameters.AddWithValue(paramNames[i], idsToDelete[i]);
                }

                deleteCmd.CommandText = $"DELETE FROM clipboard_entries WHERE id IN ({string.Join(",", paramNames)});";
                await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return imagePaths;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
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

    public async Task SaveFormatsAsync(long entryId, IReadOnlyList<ClipboardFormatData> formats, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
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
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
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
            var ruleLabel = "手动归类";
            if (activeRules > 0)
            {
                var condType = reader.IsDBNull(8) ? -1 : reader.GetInt32(8);
                ruleLabel = condType switch
                {
                    (int)AutoRuleConditionType.Regex => "正则匹配",
                    (int)AutoRuleConditionType.Json => "自动规则已启用",
                    (int)AutoRuleConditionType.UrlContains => "URL 自动匹配",
                    _ => "自动规则已启用"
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
            RuleSummaryLabel = "手动归类"
        };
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
            filePaths = JsonSerializer.Deserialize<string[]>(filePathsJson) ?? Array.Empty<string>();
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
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            LastUsedAtUtc = DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            SemanticKind = (SemanticClipKind)reader.GetInt32(14),
            PasteCount = reader.GetInt32(15),
            GroupId = reader.IsDBNull(16) ? null : reader.GetInt64(16),
            GroupName = reader.IsDBNull(17) ? null : reader.GetString(17),
            NeverAutoDelete = reader.GetInt32(18) != 0
        };
    }

    private static string EscapeFtsPhrase(string input)
    {
        return "\"" + input.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string EscapeLike(string input)
    {
        return input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }
}
