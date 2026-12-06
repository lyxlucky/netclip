using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;

namespace NetClip.Infrastructure.UrlPreview;

public sealed class SqliteUrlPreviewRepository : IUrlPreviewRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteUrlPreviewRepository> _logger;
    private volatile bool _initialized;

    public SqliteUrlPreviewRepository(
        SqliteConnectionFactory connectionFactory,
        ILogger<SqliteUrlPreviewRepository>? logger = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger ?? NullLogger<SqliteUrlPreviewRepository>.Instance;
    }

    private async Task<SqliteConnection> OpenMigratedConnectionAsync(CancellationToken ct)
    {
        var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        if (!_initialized)
        {
            await SchemaMigrator.MigrateAsync(conn, ct, _logger).ConfigureAwait(false);
            _initialized = true;
        }

        return conn;
    }

    public async Task<UrlPreviewRecord?> GetByHashAsync(string urlHash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(urlHash))
        {
            return null;
        }

        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT url_hash, canonical_url, final_url, host, status, http_status_code,
                   content_type, content_length, title, description, site_name,
                   favicon_path, thumbnail_path, thumbnail_width, thumbnail_height,
                   error_code, fetched_at_utc, expires_at_utc, last_accessed_at_utc
            FROM url_previews
            WHERE url_hash = @hash
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@hash", urlHash);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader);
    }

    public async Task UpsertAsync(UrlPreviewRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO url_previews (
                url_hash, canonical_url, final_url, host, status, http_status_code,
                content_type, content_length, title, description, site_name,
                favicon_path, thumbnail_path, thumbnail_width, thumbnail_height,
                error_code, fetched_at_utc, expires_at_utc, last_accessed_at_utc
            ) VALUES (
                @url_hash, @canonical_url, @final_url, @host, @status, @http_status_code,
                @content_type, @content_length, @title, @description, @site_name,
                @favicon_path, @thumbnail_path, @thumbnail_width, @thumbnail_height,
                @error_code, @fetched_at_utc, @expires_at_utc, @last_accessed_at_utc
            )
            ON CONFLICT(url_hash) DO UPDATE SET
                canonical_url = excluded.canonical_url,
                final_url = excluded.final_url,
                host = excluded.host,
                status = excluded.status,
                http_status_code = excluded.http_status_code,
                content_type = excluded.content_type,
                content_length = excluded.content_length,
                title = excluded.title,
                description = excluded.description,
                site_name = excluded.site_name,
                favicon_path = excluded.favicon_path,
                thumbnail_path = excluded.thumbnail_path,
                thumbnail_width = excluded.thumbnail_width,
                thumbnail_height = excluded.thumbnail_height,
                error_code = excluded.error_code,
                fetched_at_utc = excluded.fetched_at_utc,
                expires_at_utc = excluded.expires_at_utc,
                last_accessed_at_utc = excluded.last_accessed_at_utc;
            """;

        cmd.Parameters.AddWithValue("@url_hash", record.UrlHash);
        cmd.Parameters.AddWithValue("@canonical_url", record.CanonicalUrl);
        cmd.Parameters.AddWithValue("@final_url", (object?)record.FinalUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@host", record.Host);
        cmd.Parameters.AddWithValue("@status", (int)record.Status);
        cmd.Parameters.AddWithValue("@http_status_code", (object?)record.HttpStatusCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@content_type", (object?)record.ContentType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@content_length", (object?)record.ContentLength ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@title", (object?)record.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@description", (object?)record.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@site_name", (object?)record.SiteName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@favicon_path", (object?)record.FaviconPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@thumbnail_path", (object?)record.ThumbnailPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@thumbnail_width", (object?)record.ThumbnailWidth ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@thumbnail_height", (object?)record.ThumbnailHeight ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@error_code", (object?)record.ErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@fetched_at_utc", record.FetchedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@expires_at_utc", record.ExpiresAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@last_accessed_at_utc", record.LastAccessedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task TouchLastAccessedAsync(string urlHash, DateTimeOffset accessedAtUtc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(urlHash))
        {
            return;
        }

        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE url_previews SET last_accessed_at_utc = @ts WHERE url_hash = @hash;";
        cmd.Parameters.AddWithValue("@ts", accessedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@hash", urlHash);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> DeleteExpiredAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var nowIso = nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        var removedAssets = new List<string>();
        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT favicon_path, thumbnail_path
                FROM url_previews
                WHERE expires_at_utc <= @now;
                """;
            selectCmd.Parameters.AddWithValue("@now", nowIso);
            await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.IsDBNull(0)) removedAssets.Add(reader.GetString(0));
                if (!reader.IsDBNull(1)) removedAssets.Add(reader.GetString(1));
            }
        }

        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM url_previews WHERE expires_at_utc <= @now;";
            delCmd.Parameters.AddWithValue("@now", nowIso);
            await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return removedAssets;
    }

    public async Task<IReadOnlyList<string>> EvictOldestAsync(int count, CancellationToken ct = default)
    {
        if (count <= 0)
        {
            return Array.Empty<string>();
        }

        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var hashes = new List<string>(count);
        var assets = new List<string>(count * 2);

        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT url_hash, favicon_path, thumbnail_path
                FROM url_previews
                ORDER BY last_accessed_at_utc ASC
                LIMIT @limit;
                """;
            selectCmd.Parameters.AddWithValue("@limit", count);
            await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                hashes.Add(reader.GetString(0));
                if (!reader.IsDBNull(1)) assets.Add(reader.GetString(1));
                if (!reader.IsDBNull(2)) assets.Add(reader.GetString(2));
            }
        }

        foreach (var h in hashes)
        {
            await using var delCmd = conn.CreateCommand();
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM url_previews WHERE url_hash = @hash;";
            delCmd.Parameters.AddWithValue("@hash", h);
            await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return assets;
    }

    public async Task<HashSet<string>> GetReferencedAssetFileNamesAsync(CancellationToken ct = default)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT favicon_path FROM url_previews WHERE favicon_path IS NOT NULL AND favicon_path != ''
            UNION
            SELECT thumbnail_path FROM url_previews WHERE thumbnail_path IS NOT NULL AND thumbnail_path != '';
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var val = reader.GetString(0);
            if (!string.IsNullOrWhiteSpace(val))
            {
                set.Add(val);
            }
        }

        return set;
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM url_previews;";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> GetCountAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenMigratedConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM url_previews;";
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is long v ? (int)v : 0;
    }

    private static UrlPreviewRecord ReadRecord(SqliteDataReader r)
    {
        return new UrlPreviewRecord
        {
            UrlHash = r.GetString(0),
            CanonicalUrl = r.GetString(1),
            FinalUrl = r.IsDBNull(2) ? null : r.GetString(2),
            Host = r.GetString(3),
            Status = Enum.IsDefined(typeof(UrlPreviewStatus), r.GetInt32(4))
                ? (UrlPreviewStatus)r.GetInt32(4)
                : UrlPreviewStatus.Failed,
            HttpStatusCode = r.IsDBNull(5) ? null : r.GetInt32(5),
            ContentType = r.IsDBNull(6) ? null : r.GetString(6),
            ContentLength = r.IsDBNull(7) ? null : r.GetInt64(7),
            Title = r.IsDBNull(8) ? null : r.GetString(8),
            Description = r.IsDBNull(9) ? null : r.GetString(9),
            SiteName = r.IsDBNull(10) ? null : r.GetString(10),
            FaviconPath = r.IsDBNull(11) ? null : r.GetString(11),
            ThumbnailPath = r.IsDBNull(12) ? null : r.GetString(12),
            ThumbnailWidth = r.IsDBNull(13) ? null : r.GetInt32(13),
            ThumbnailHeight = r.IsDBNull(14) ? null : r.GetInt32(14),
            ErrorCode = r.IsDBNull(15) ? null : r.GetString(15),
            FetchedAtUtc = ParseIsoUtc(r.GetString(16)),
            ExpiresAtUtc = ParseIsoUtc(r.GetString(17)),
            LastAccessedAtUtc = ParseIsoUtc(r.GetString(18))
        };
    }

    private static DateTimeOffset ParseIsoUtc(string raw)
        => DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt
            : DateTimeOffset.UtcNow;
}
