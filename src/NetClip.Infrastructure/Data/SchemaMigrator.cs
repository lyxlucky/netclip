using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Localization;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public static class SchemaMigrator
{
    public const int FtsMaxIndexedChars = 65536;
    public const int LatestSchemaVersion = 12;

    public static async Task MigrateAsync(
        SqliteConnection connection,
        CancellationToken ct = default,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        var currentVersion = await GetUserVersionAsync(connection, ct).ConfigureAwait(false);
        if (currentVersion >= LatestSchemaVersion)
        {
            return;
        }

        var totalSw = Stopwatch.GetTimestamp();
        log.SchemaMigrationStarted(currentVersion, LatestSchemaVersion);

        var needsForeignKeysDisabled = currentVersion < 9;
        if (needsForeignKeysDisabled)
        {
            await SetForeignKeysAsync(connection, enabled: false, ct).ConfigureAwait(false);
        }

        try
        {
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                if (currentVersion < 1)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion1Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(1, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 2)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion2Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(2, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 3)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion3Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(3, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 4)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion4Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(4, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 5)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion5Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(5, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 6)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion6Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(6, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 7)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion7Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(7, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 8)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion8Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(8, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 9)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion9Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(9, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 10)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion10Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(10, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 11)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion11Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(11, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                if (currentVersion < 12)
                {
                    var stepSw = Stopwatch.GetTimestamp();
                    await ApplyVersion12Async(connection, tx, ct).ConfigureAwait(false);
                    log.SchemaMigrationStepApplied(12, Stopwatch.GetElapsedTime(stepSw).TotalMilliseconds);
                }

                await SetUserVersionAsync(connection, tx, LatestSchemaVersion, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                log.SchemaMigrationCompleted(currentVersion, LatestSchemaVersion, Stopwatch.GetElapsedTime(totalSw).TotalMilliseconds);
            }
            catch (Exception ex)
            {
                log.SchemaMigrationFailed(ex, currentVersion, LatestSchemaVersion);
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            if (needsForeignKeysDisabled)
            {
                await SetForeignKeysAsync(connection, enabled: true, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task SetForeignKeysAsync(SqliteConnection connection, bool enabled, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = enabled ? "PRAGMA foreign_keys = ON;" : "PRAGMA foreign_keys = OFF;";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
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

    private static async Task ApplyVersion2Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS clip_groups (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                name           TEXT    NOT NULL UNIQUE,
                description    TEXT    NOT NULL DEFAULT '',
                icon_key       TEXT    NOT NULL DEFAULT 'folder',
                accent_kind    TEXT    NOT NULL DEFAULT 'secondary',
                created_at_utc TEXT    NOT NULL
            );

            CREATE TABLE IF NOT EXISTS auto_rules (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                name              TEXT    NOT NULL,
                condition_type    INTEGER NOT NULL,
                pattern           TEXT    NOT NULL DEFAULT '',
                source_app_filter TEXT    NULL,
                target_group_id   INTEGER NOT NULL REFERENCES clip_groups(id) ON DELETE CASCADE,
                is_enabled        INTEGER NOT NULL DEFAULT 1,
                priority          INTEGER NOT NULL DEFAULT 100
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "semantic_kind", "INTEGER NOT NULL DEFAULT 0", ct).ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "paste_count", "INTEGER NOT NULL DEFAULT 0", ct).ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "group_id", "INTEGER NULL REFERENCES clip_groups(id) ON DELETE SET NULL", ct).ConfigureAwait(false);

        await using (var idxCmd = connection.CreateCommand())
        {
            idxCmd.Transaction = tx;
            idxCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_entries_group_order
                    ON clipboard_entries (group_id, is_pinned DESC, last_used_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_entries_semantic_order
                    ON clipboard_entries (semantic_kind, is_pinned DESC, last_used_at_utc DESC);
                """;
            await idxCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Seed default everyday sample groups & auto-rules only on a fresh empty database
        await using var countCmd = connection.CreateCommand();
        countCmd.Transaction = tx;
        countCmd.CommandText = "SELECT (SELECT COUNT(*) FROM clip_groups) + (SELECT COUNT(*) FROM clipboard_entries);";
        var existingCount = (long)(await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        if (existingCount == 0)
        {
            var now = DateTimeOffset.UtcNow.ToString("O");
            var linksGroupName = Loc.T(LKeys.Infra_Seed_GroupApiName);
            var snippetsGroupName = Loc.T(LKeys.Infra_Seed_GroupCliName);
            var workGroupName = Loc.T(LKeys.Infra_Seed_GroupDocsName);
            await using var seedCmd = connection.CreateCommand();
            seedCmd.Transaction = tx;
            seedCmd.CommandText = """
                INSERT INTO clip_groups (name, description, icon_key, accent_kind, created_at_utc) VALUES
                    (@linksName, @linksDesc, 'link', 'secondary', @now),
                    (@snippetsName, @snippetsDesc, 'description', 'tertiary', @now),
                    (@workName, @workDesc, 'folder', 'neutral', @now);

                INSERT INTO auto_rules (name, condition_type, pattern, source_app_filter, target_group_id, is_enabled, priority)
                SELECT @ruleLinks, 2, 'https://', NULL, id, 1, 10 FROM clip_groups WHERE name = @linksName;

                INSERT INTO auto_rules (name, condition_type, pattern, source_app_filter, target_group_id, is_enabled, priority)
                SELECT @ruleWork, 3, 'WINWORD', NULL, id, 1, 20 FROM clip_groups WHERE name = @workName;

                INSERT INTO auto_rules (name, condition_type, pattern, source_app_filter, target_group_id, is_enabled, priority)
                SELECT @ruleSnippets, 1, '^(回复模板|会议纪要|常用话术|Template|Note)[:：]', NULL, id, 0, 30 FROM clip_groups WHERE name = @snippetsName;
                """;
            seedCmd.Parameters.AddWithValue("@now", now);
            seedCmd.Parameters.AddWithValue("@linksName", linksGroupName);
            seedCmd.Parameters.AddWithValue("@linksDesc", Loc.T(LKeys.Infra_Seed_GroupApiDesc));
            seedCmd.Parameters.AddWithValue("@snippetsName", snippetsGroupName);
            seedCmd.Parameters.AddWithValue("@snippetsDesc", Loc.T(LKeys.Infra_Seed_GroupCliDesc));
            seedCmd.Parameters.AddWithValue("@workName", workGroupName);
            seedCmd.Parameters.AddWithValue("@workDesc", Loc.T(LKeys.Infra_Seed_GroupDocsDesc));
            seedCmd.Parameters.AddWithValue("@ruleLinks", Loc.T(LKeys.Infra_Seed_RuleJsonName));
            seedCmd.Parameters.AddWithValue("@ruleWork", Loc.T(LKeys.Infra_Seed_RuleCliName));
            seedCmd.Parameters.AddWithValue("@ruleSnippets", Loc.T(LKeys.Infra_Seed_RuleDocsName));
            await seedCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task ApplyVersion3Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "never_auto_delete", "INTEGER NOT NULL DEFAULT 0", ct)
            .ConfigureAwait(false);

        // Rebuild FTS5 table as self-contained trigram index capped at FtsMaxIndexedChars (64K chars)
        // so multi-megabyte log clips never bloat the trigram index or slow down writes,
        // while clipboard_entries.text_content preserves the full original text.
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            DROP TRIGGER IF EXISTS trg_entries_ai;
            DROP TRIGGER IF EXISTS trg_entries_ad;
            DROP TRIGGER IF EXISTS trg_entries_au;
            DROP TABLE IF EXISTS clipboard_entries_fts;

            CREATE VIRTUAL TABLE clipboard_entries_fts USING fts5(
                text_content,
                preview_text,
                source_app,
                tokenize='trigram'
            );

            CREATE TRIGGER trg_entries_ai AFTER INSERT ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (new.id, substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}), new.preview_text, COALESCE(new.source_app, ''));
            END;

            CREATE TRIGGER trg_entries_ad AFTER DELETE ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
            END;

            CREATE TRIGGER trg_entries_au AFTER UPDATE OF text_content, preview_text, source_app ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (new.id, substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}), new.preview_text, COALESCE(new.source_app, ''));
            END;

            INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
            SELECT id, substr(COALESCE(text_content, ''), 1, {FtsMaxIndexedChars}), preview_text, COALESCE(source_app, '')
            FROM clipboard_entries;
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion4Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS clipboard_formats (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                entry_id     INTEGER NOT NULL REFERENCES clipboard_entries(id) ON DELETE CASCADE,
                format_name  TEXT    NOT NULL,
                data_blob    BLOB    NOT NULL,
                UNIQUE(entry_id, format_name)
            );

            CREATE INDEX IF NOT EXISTS idx_formats_entry_id
                ON clipboard_formats (entry_id);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion5Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "hotkey_gesture", "TEXT NULL", ct)
            .ConfigureAwait(false);

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS copy_buffers (
                slot           INTEGER PRIMARY KEY CHECK(slot BETWEEN 1 AND 3),
                text_content   TEXT    NOT NULL,
                preview_text   TEXT    NOT NULL,
                updated_at_utc TEXT    NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion6Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "alias", "TEXT NULL", ct)
            .ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "is_from_lan", "INTEGER NOT NULL DEFAULT 0", ct)
            .ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "origin_device_name", "TEXT NULL", ct)
            .ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "clipboard_entries", "origin_device_ip", "TEXT NULL", ct)
            .ConfigureAwait(false);

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            CREATE TABLE IF NOT EXISTS sync_peers (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                device_name        TEXT    NOT NULL,
                host               TEXT    NOT NULL,
                port               INTEGER NOT NULL DEFAULT 23443,
                shared_key         TEXT    NOT NULL DEFAULT '',
                key_fingerprint    TEXT    NOT NULL DEFAULT '',
                direction          INTEGER NOT NULL DEFAULT 0,
                is_online          INTEGER NOT NULL DEFAULT 0,
                latency_ms         INTEGER NULL,
                last_error_code    TEXT    NULL,
                last_error_message TEXT    NULL,
                last_attempt_utc   TEXT    NULL,
                created_at_utc     TEXT    NOT NULL,
                UNIQUE(host, port)
            );

            CREATE INDEX IF NOT EXISTS idx_entries_lan_order
                ON clipboard_entries (is_from_lan, is_pinned DESC, last_used_at_utc DESC);

            DROP TRIGGER IF EXISTS trg_entries_ai;
            DROP TRIGGER IF EXISTS trg_entries_ad;
            DROP TRIGGER IF EXISTS trg_entries_au;
            DROP TABLE IF EXISTS clipboard_entries_fts;

            CREATE VIRTUAL TABLE clipboard_entries_fts USING fts5(
                text_content,
                preview_text,
                source_app,
                tokenize='trigram'
            );

            CREATE TRIGGER trg_entries_ai AFTER INSERT ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (
                    new.id,
                    substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}),
                    COALESCE(new.alias, '') || ' ' || new.preview_text,
                    COALESCE(new.source_app, COALESCE(new.origin_device_name, ''))
                );
            END;

            CREATE TRIGGER trg_entries_ad AFTER DELETE ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
            END;

            CREATE TRIGGER trg_entries_au AFTER UPDATE OF text_content, preview_text, alias, source_app, origin_device_name ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (
                    new.id,
                    substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}),
                    COALESCE(new.alias, '') || ' ' || new.preview_text,
                    COALESCE(new.source_app, COALESCE(new.origin_device_name, ''))
                );
            END;

            INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
            SELECT
                id,
                substr(COALESCE(text_content, ''), 1, {FtsMaxIndexedChars}),
                COALESCE(alias, '') || ' ' || preview_text,
                COALESCE(source_app, COALESCE(origin_device_name, ''))
            FROM clipboard_entries;
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion7Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_entries_image_path
                ON clipboard_entries (image_path)
                WHERE image_path IS NOT NULL AND image_path != '';

            CREATE INDEX IF NOT EXISTS idx_entries_hotkey_gesture
                ON clipboard_entries (hotkey_gesture)
                WHERE hotkey_gesture IS NOT NULL AND hotkey_gesture != '';

            CREATE INDEX IF NOT EXISTS idx_entries_unprotected
                ON clipboard_entries (last_used_at_utc DESC, id DESC)
                WHERE is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0 AND (hotkey_gesture IS NULL OR hotkey_gesture = '');

            CREATE INDEX IF NOT EXISTS idx_entries_created_at
                ON clipboard_entries (created_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_most_pasted
                ON clipboard_entries (is_pinned DESC, paste_count DESC, last_used_at_utc DESC, id DESC);

            CREATE INDEX IF NOT EXISTS idx_auto_rules_group
                ON auto_rules (target_group_id, is_enabled, priority);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion8Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await EnsureColumnExistsAsync(connection, tx, "sync_peers", "device_id", "TEXT NULL", ct).ConfigureAwait(false);
        await EnsureColumnExistsAsync(connection, tx, "sync_peers", "is_enabled", "INTEGER NOT NULL DEFAULT 1", ct).ConfigureAwait(false);

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_sync_peers_device_id
                ON sync_peers (device_id)
                WHERE device_id IS NOT NULL AND device_id != '';
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion9Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        // Rebuild clipboard_entries to drop the rigid UNIQUE constraint on content_hash
        // and replace it with a non-unique lookup index so disabling AutoDeduplicateAndPromote
        // genuinely inserts new history entries instead of hiding duplicates.
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            DROP TRIGGER IF EXISTS trg_entries_ai;
            DROP TRIGGER IF EXISTS trg_entries_ad;
            DROP TRIGGER IF EXISTS trg_entries_au;

            CREATE TABLE clipboard_entries_v9 (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                content_type       INTEGER NOT NULL,
                content_hash       TEXT    NOT NULL,
                text_content       TEXT    NULL,
                preview_text       TEXT    NOT NULL,
                image_path         TEXT    NULL,
                image_width        INTEGER NULL,
                image_height       INTEGER NULL,
                file_paths_json    TEXT    NULL,
                byte_size          INTEGER NOT NULL DEFAULT 0,
                source_app         TEXT    NULL,
                is_pinned          INTEGER NOT NULL DEFAULT 0,
                created_at_utc     TEXT    NOT NULL,
                last_used_at_utc   TEXT    NOT NULL,
                semantic_kind      INTEGER NOT NULL DEFAULT 0,
                paste_count        INTEGER NOT NULL DEFAULT 0,
                group_id           INTEGER NULL REFERENCES clip_groups(id) ON DELETE SET NULL,
                never_auto_delete  INTEGER NOT NULL DEFAULT 0,
                hotkey_gesture     TEXT    NULL,
                alias              TEXT    NULL,
                is_from_lan        INTEGER NOT NULL DEFAULT 0,
                origin_device_name TEXT    NULL,
                origin_device_ip   TEXT    NULL
            );

            INSERT INTO clipboard_entries_v9 (
                id, content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc,
                semantic_kind, paste_count, group_id, never_auto_delete,
                hotkey_gesture, alias, is_from_lan, origin_device_name, origin_device_ip
            )
            SELECT
                id, content_type, content_hash, text_content, preview_text,
                image_path, image_width, image_height, file_paths_json,
                byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc,
                semantic_kind, paste_count, group_id, never_auto_delete,
                hotkey_gesture, alias, is_from_lan, origin_device_name, origin_device_ip
            FROM clipboard_entries;

            DROP TABLE clipboard_entries;
            ALTER TABLE clipboard_entries_v9 RENAME TO clipboard_entries;

            CREATE INDEX IF NOT EXISTS idx_entries_content_hash
                ON clipboard_entries (content_hash, last_used_at_utc DESC, id DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_order
                ON clipboard_entries (is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_type_order
                ON clipboard_entries (content_type, is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_group_order
                ON clipboard_entries (group_id, is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_semantic_order
                ON clipboard_entries (semantic_kind, is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_lan_order
                ON clipboard_entries (is_from_lan, is_pinned DESC, last_used_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_image_path
                ON clipboard_entries (image_path)
                WHERE image_path IS NOT NULL AND image_path != '';

            CREATE INDEX IF NOT EXISTS idx_entries_hotkey_gesture
                ON clipboard_entries (hotkey_gesture)
                WHERE hotkey_gesture IS NOT NULL AND hotkey_gesture != '';

            CREATE INDEX IF NOT EXISTS idx_entries_unprotected
                ON clipboard_entries (last_used_at_utc DESC, id DESC)
                WHERE is_pinned = 0 AND group_id IS NULL AND never_auto_delete = 0 AND (hotkey_gesture IS NULL OR hotkey_gesture = '');

            CREATE INDEX IF NOT EXISTS idx_entries_created_at
                ON clipboard_entries (created_at_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_entries_most_pasted
                ON clipboard_entries (is_pinned DESC, paste_count DESC, last_used_at_utc DESC, id DESC);

            CREATE TRIGGER trg_entries_ai AFTER INSERT ON clipboard_entries BEGIN
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (
                    new.id,
                    substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}),
                    COALESCE(new.alias, '') || ' ' || new.preview_text,
                    COALESCE(new.source_app, COALESCE(new.origin_device_name, ''))
                );
            END;

            CREATE TRIGGER trg_entries_ad AFTER DELETE ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
            END;

            CREATE TRIGGER trg_entries_au AFTER UPDATE OF text_content, preview_text, alias, source_app, origin_device_name ON clipboard_entries BEGIN
                DELETE FROM clipboard_entries_fts WHERE rowid = old.id;
                INSERT INTO clipboard_entries_fts(rowid, text_content, preview_text, source_app)
                VALUES (
                    new.id,
                    substr(COALESCE(new.text_content, ''), 1, {FtsMaxIndexedChars}),
                    COALESCE(new.alias, '') || ' ' || new.preview_text,
                    COALESCE(new.source_app, COALESCE(new.origin_device_name, ''))
                );
            END;
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion10Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS url_previews (
                url_hash             TEXT    PRIMARY KEY,
                canonical_url        TEXT    NOT NULL,
                final_url            TEXT    NULL,
                host                 TEXT    NOT NULL,
                status               INTEGER NOT NULL DEFAULT 0,
                http_status_code     INTEGER NULL,
                content_type         TEXT    NULL,
                content_length       INTEGER NULL,
                title                TEXT    NULL,
                description          TEXT    NULL,
                site_name            TEXT    NULL,
                favicon_path         TEXT    NULL,
                thumbnail_path       TEXT    NULL,
                thumbnail_width      INTEGER NULL,
                thumbnail_height     INTEGER NULL,
                error_code           TEXT    NULL,
                fetched_at_utc       TEXT    NOT NULL,
                expires_at_utc       TEXT    NOT NULL,
                last_accessed_at_utc TEXT    NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_url_previews_expires
                ON url_previews (expires_at_utc);

            CREATE INDEX IF NOT EXISTS idx_url_previews_last_accessed
                ON url_previews (last_accessed_at_utc);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion11Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        // Covering index for GetStatsAsync() so SQLite aggregates all 13 stats counters via an
        // index-only scan (~450 KB for 10k rows) instead of scanning full inline text_content pages.
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_entries_stats_cover
                ON clipboard_entries (content_type, semantic_kind, is_pinned, is_from_lan, byte_size, created_at_utc);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyVersion12Async(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        // Partial covering index for GetTopSourceAppsAsync() so SQLite groups and aggregates
        // source_app counts via an index-only scan without reading inline text_content pages or building a GROUP BY temp B-tree.
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_entries_source_app_cover
                ON clipboard_entries (source_app COLLATE NOCASE, last_used_at_utc)
                WHERE source_app IS NOT NULL AND source_app != '';
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        await using var checkCmd = connection.CreateCommand();
        checkCmd.Transaction = tx;
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        var exists = false;
        await using (var reader = await checkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (!exists)
        {
            await using var alterCmd = connection.CreateCommand();
            alterCmd.Transaction = tx;
            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
            await alterCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }
}
