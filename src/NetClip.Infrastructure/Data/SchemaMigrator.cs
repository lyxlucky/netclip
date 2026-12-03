using Microsoft.Data.Sqlite;

namespace NetClip.Infrastructure.Data;

public static class SchemaMigrator
{
    private const int LatestSchemaVersion = 1;

    public static async Task MigrateAsync(SqliteConnection connection, CancellationToken ct = default)
    {
        var currentVersion = await GetUserVersionAsync(connection, ct).ConfigureAwait(false);
        if (currentVersion >= LatestSchemaVersion)
        {
            return;
        }

        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            if (currentVersion < 1)
            {
                await ApplyVersion1Async(connection, tx, ct).ConfigureAwait(false);
            }

            await SetUserVersionAsync(connection, tx, LatestSchemaVersion, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<int> GetUserVersionAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is long v ? (int)v : 0;
    }

    private static async Task SetUserVersionAsync(SqliteConnection connection, SqliteTransaction tx, int version, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA user_version = {version};";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion1Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS clipboard_entries (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                content_type     INTEGER NOT NULL,
                content_hash     TEXT    NOT NULL UNIQUE,
                text_content     TEXT    NULL,
                preview_text     TEXT    NOT NULL,
                image_path       TEXT    NULL,
                image_width      INTEGER NULL,
                image_height     INTEGER NULL,
                file_paths_json  TEXT    NULL,
                byte_size        INTEGER NOT NULL DEFAULT 0,
                source_app       TEXT    NULL,
                is_pinned        INTEGER NOT NULL DEFAULT 0,
                created_at_utc   TEXT    NOT NULL,
                last_used_at_utc TEXT    NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_entries_order
                ON clipboard_entries (is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_type_order
                ON clipboard_entries (content_type, is_pinned DESC, last_used_at_utc DESC);

            CREATE VIRTUAL TABLE IF NOT EXISTS clipboard_entries_fts USING fts5(
                text_content,
                preview_text,
                source_app,
                content='clipboard_entries',
                content_rowid='id',
                tokenize='trigram'
            );

            CREATE TRIGGER IF NOT EXISTS trg_entries_ai AFTER INSERT ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (new.id, COALESCE(new.text_content, ''), new.preview_text, COALESCE(new.source_app, ''));
            END;

            CREATE TRIGGER IF NOT EXISTS trg_entries_ad AFTER DELETE ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(clipboard_entries_fts, rowid, text_content, preview_text, source_app)
                VALUES ('delete', old.id, COALESCE(old.text_content, ''), old.preview_text, COALESCE(old.source_app, ''));
            END;

            CREATE TRIGGER IF NOT EXISTS trg_entries_au AFTER UPDATE ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(clipboard_entries_fts, rowid, text_content, preview_text, source_app)
                VALUES ('delete', old.id, COALESCE(old.text_content, ''), old.preview_text, COALESCE(old.source_app, ''));
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (new.id, COALESCE(new.text_content, ''), new.preview_text, COALESCE(new.source_app, ''));
            END;

            CREATE TABLE IF NOT EXISTS app_settings (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
