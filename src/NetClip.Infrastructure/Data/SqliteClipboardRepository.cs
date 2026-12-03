using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteClipboardRepository : IClipboardRepository
{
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

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clipboard_entries (
                content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc
            )
            VALUES (
                @content_type, @content_hash, @text_content, @preview_text,
                @image_path, @image_width, @image_height, @file_paths_json,
                @byte_size, @source_app, @is_pinned, @created_at_utc, @last_used_at_utc
            )
            ON CONFLICT(content_hash) DO UPDATE SET
                last_used_at_utc = excluded.last_used_at_utc,
                source_app = COALESCE(excluded.source_app, clipboard_entries.source_app)
            RETURNING
                id, content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc;
            """;

        cmd.Parameters.AddWithValue("@content_type", (int)entry.ContentType);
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
        cmd.Parameters.AddWithValue("@created_at_utc", entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@last_used_at_utc", entry.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return ReadEntry(reader);
        }

        throw new InvalidOperationException("Failed to upsert clipboard entry.");
    }

    public async Task<IReadOnlyList<ClipboardEntry>> QueryAsync(ClipboardQuery query, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        var search = query.SearchText?.Trim();
        var hasSearch = !string.IsNullOrEmpty(search);
        var useFts = hasSearch && search!.Length >= 3;

        var sql = new StringBuilder();
        sql.Append("""
            SELECT
                e.id, e.content_type, e.content_hash, e.text_content, e.preview_text,
                e.image_path, e.image_width, e.image_height, e.file_paths_json,
                e.byte_size, e.source_app, e.is_pinned, e.created_at_utc, e.last_used_at_utc
            FROM clipboard_entries e
            """);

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

        if (query.PinnedOnly)
        {
            conditions.Add("e.is_pinned = 1");
        }

        if (hasSearch)
        {
            if (useFts)
            {
                conditions.Add("clipboard_entries_fts MATCH @fts_query");
                cmd.Parameters.AddWithValue("@fts_query", EscapeFtsPhrase(search!));
            }
            else
            {
                conditions.Add("""
                    (
                        COALESCE(e.text_content, '') LIKE @like_pattern ESCAPE '\'
                        OR e.preview_text LIKE @like_pattern ESCAPE '\'
                        OR COALESCE(e.source_app, '') LIKE @like_pattern ESCAPE '\'
                    )
                    """);
                cmd.Parameters.AddWithValue("@like_pattern", "%" + EscapeLike(search!) + "%");
            }
        }

        if (conditions.Count > 0)
        {
            sql.Append(" WHERE ");
            sql.Append(string.Join(" AND ", conditions));
        }

        sql.Append(" ORDER BY e.is_pinned DESC, e.last_used_at_utc DESC, e.id DESC LIMIT @limit OFFSET @offset;");
        cmd.Parameters.AddWithValue("@limit", Math.Clamp(query.Limit, 1, 2000));
        cmd.Parameters.AddWithValue("@offset", Math.Max(0, query.Offset));
        cmd.CommandText = sql.ToString();

        var results = new List<ClipboardEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(ReadEntry(reader));
        }

        return results;
    }

    public async Task<ClipboardEntry?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                id, content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc
            FROM clipboard_entries
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadEntry(reader) : null;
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
                COALESCE(SUM(CASE WHEN is_pinned = 1 THEN 1 ELSE 0 END), 0)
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
                reader.GetInt32(4));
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

    public async Task TouchLastUsedAsync(long id, DateTimeOffset usedAtUtc, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clipboard_entries SET last_used_at_utc = @ts WHERE id = @id;";
        cmd.Parameters.AddWithValue("@ts", usedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ClipboardEntry?> UpdateTextEntryAsync(
        long id,
        string newText,
        string newPreviewText,
        string newContentHash,
        long newByteSize,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var ts = updatedAtUtc.ToString("O", CultureInfo.InvariantCulture);

            // Check if another entry already has the target content_hash to avoid UNIQUE constraint violation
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
                // Preserve pinned status if either the edited row or the conflicting row was pinned
                var editedWasPinned = false;
                await using (var pinCmd = conn.CreateCommand())
                {
                    pinCmd.Transaction = tx;
                    pinCmd.CommandText = "SELECT is_pinned FROM clipboard_entries WHERE id = @id;";
                    pinCmd.Parameters.AddWithValue("@id", id);
                    var p = await pinCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    editedWasPinned = p is long pv && pv != 0;
                }

                await using (var deleteCmd = conn.CreateCommand())
                {
                    deleteCmd.Transaction = tx;
                    deleteCmd.CommandText = "DELETE FROM clipboard_entries WHERE id = @id;";
                    deleteCmd.Parameters.AddWithValue("@id", id);
                    await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using var mergeCmd = conn.CreateCommand();
                mergeCmd.Transaction = tx;
                mergeCmd.CommandText = """
                    UPDATE clipboard_entries
                    SET last_used_at_utc = @ts,
                        is_pinned = CASE WHEN @pin = 1 THEN 1 ELSE is_pinned END
                    WHERE id = @conflict_id
                    RETURNING
                        id, content_type, content_hash, text_content, preview_text,
                        image_path, image_width, image_height, file_paths_json,
                        byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc;
                    """;
                mergeCmd.Parameters.AddWithValue("@ts", ts);
                mergeCmd.Parameters.AddWithValue("@pin", editedWasPinned ? 1 : 0);
                mergeCmd.Parameters.AddWithValue("@conflict_id", conflictId.Value);

                ClipboardEntry? merged = null;
                await using (var reader = await mergeCmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        merged = ReadEntry(reader);
                    }
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
                return merged;
            }

            await using var updateCmd = conn.CreateCommand();
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE clipboard_entries
                SET text_content = @text_content,
                    preview_text = @preview_text,
                    content_hash = @content_hash,
                    byte_size = @byte_size,
                    last_used_at_utc = @ts
                WHERE id = @id
                RETURNING
                    id, content_type, content_hash, text_content, preview_text,
                    image_path, image_width, image_height, file_paths_json,
                    byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc;
                """;
            updateCmd.Parameters.AddWithValue("@text_content", newText);
            updateCmd.Parameters.AddWithValue("@preview_text", newPreviewText);
            updateCmd.Parameters.AddWithValue("@content_hash", newContentHash);
            updateCmd.Parameters.AddWithValue("@byte_size", newByteSize);
            updateCmd.Parameters.AddWithValue("@ts", ts);
            updateCmd.Parameters.AddWithValue("@id", id);

            ClipboardEntry? updated = null;
            await using (var reader = await updateCmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    updated = ReadEntry(reader);
                }
            }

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
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE clipboard_entries
            SET preview_text = @preview_text
            WHERE id = @id
            RETURNING
                id, content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc;
            """;
        cmd.Parameters.AddWithValue("@preview_text", newPreviewText);
        cmd.Parameters.AddWithValue("@id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadEntry(reader) : null;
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
                selectCmd.CommandText = "SELECT image_path FROM clipboard_entries WHERE is_pinned = 0 AND image_path IS NOT NULL;";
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
                deleteCmd.CommandText = "DELETE FROM clipboard_entries WHERE is_pinned = 0;";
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
                    WHERE is_pinned = 0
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

    private static ClipboardEntry ReadEntry(SqliteDataReader reader)
    {
        var filePathsJson = reader.IsDBNull(8) ? null : reader.GetString(8);
        IReadOnlyList<string> filePaths = Array.Empty<string>();
        if (!string.IsNullOrWhiteSpace(filePathsJson))
        {
            filePaths = JsonSerializer.Deserialize<string[]>(filePathsJson) ?? Array.Empty<string>();
        }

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
            ByteSize = reader.GetInt64(9),
            SourceApp = reader.IsDBNull(10) ? null : reader.GetString(10),
            IsPinned = reader.GetInt32(11) != 0,
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            LastUsedAtUtc = DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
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
