using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteLanPeerRepository : ILanPeerRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ISecretProtector _secretProtector;
    private readonly ILogger<SqliteLanPeerRepository> _logger;

    public SqliteLanPeerRepository(
        SqliteConnectionFactory connectionFactory,
        ISecretProtector? secretProtector = null,
        ILogger<SqliteLanPeerRepository>? logger = null)
    {
        _connectionFactory = connectionFactory;
        _secretProtector = secretProtector ?? NullSecretProtector.Instance;
        _logger = logger ?? NullLogger<SqliteLanPeerRepository>.Instance;
    }

    public async Task<IReadOnlyList<LanPeer>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct, _logger).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, device_name, host, port, shared_key, key_fingerprint,
                   direction, is_online, latency_ms, last_error_code, last_error_message,
                   last_attempt_utc, created_at_utc, device_id, is_enabled
            FROM sync_peers
            ORDER BY is_enabled DESC, is_online DESC, id ASC;
            """;

        var peers = new List<LanPeer>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            peers.Add(ReadPeer(reader));
        }

        return peers;
    }

    public async Task<LanPeer> UpsertAsync(LanPeer peer, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct).ConfigureAwait(false);

        var protectedKey = _secretProtector.Protect(peer.SharedKey);
        var host = peer.Host.Trim();

        // When editing an existing peer (Id > 0), update directly by Id so Host/Port changes do not create duplicates
        if (peer.Id > 0)
        {
            await using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = """
                UPDATE sync_peers
                SET device_name = @device_name,
                    device_id = COALESCE(@device_id, device_id),
                    host = @host,
                    port = @port,
                    shared_key = @shared_key,
                    key_fingerprint = @key_fingerprint,
                    direction = @direction,
                    is_enabled = @is_enabled,
                    is_online = @is_online,
                    latency_ms = @latency_ms,
                    last_error_code = @last_error_code,
                    last_error_message = @last_error_message,
                    last_attempt_utc = @last_attempt_utc
                WHERE id = @id;
                """;
            BindPeerParameters(updateCmd, peer, host, protectedKey);
            updateCmd.Parameters.AddWithValue("@id", peer.Id);
            var rows = await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (rows > 0)
            {
                _logger.LanPeerUpserted(peer.Id, peer.DeviceName, host, peer.Port, peer.Direction.ToString(), peer.IsEnabled);
                return peer;
            }
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sync_peers (
                device_name, device_id, host, port, shared_key, key_fingerprint,
                direction, is_enabled, is_online, latency_ms, last_error_code, last_error_message,
                last_attempt_utc, created_at_utc
            )
            VALUES (
                @device_name, @device_id, @host, @port, @shared_key, @key_fingerprint,
                @direction, @is_enabled, @is_online, @latency_ms, @last_error_code, @last_error_message,
                @last_attempt_utc, @created_at_utc
            )
            ON CONFLICT(host, port) DO UPDATE SET
                device_name = excluded.device_name,
                device_id = COALESCE(excluded.device_id, sync_peers.device_id),
                shared_key = excluded.shared_key,
                key_fingerprint = excluded.key_fingerprint,
                direction = excluded.direction,
                is_enabled = excluded.is_enabled,
                is_online = excluded.is_online,
                latency_ms = excluded.latency_ms,
                last_error_code = excluded.last_error_code,
                last_error_message = excluded.last_error_message,
                last_attempt_utc = excluded.last_attempt_utc
            RETURNING id;
            """;

        BindPeerParameters(cmd, peer, host, protectedKey);
        cmd.Parameters.AddWithValue("@created_at_utc", peer.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));

        var id = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        _logger.LanPeerUpserted(id, peer.DeviceName, host, peer.Port, peer.Direction.ToString(), peer.IsEnabled);
        return peer with { Id = id };
    }

    public async Task UpdateEndpointAsync(
        long peerId,
        string host,
        int port,
        string? deviceName,
        string? deviceId,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE sync_peers
            SET host = @host,
                port = @port,
                device_name = COALESCE(@device_name, device_name),
                device_id = COALESCE(@device_id, device_id)
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@host", host.Trim());
        cmd.Parameters.AddWithValue("@port", Math.Clamp(port, 1, 65535));
        cmd.Parameters.AddWithValue("@device_name", string.IsNullOrWhiteSpace(deviceName) ? DBNull.Value : deviceName.Trim());
        cmd.Parameters.AddWithValue("@device_id", string.IsNullOrWhiteSpace(deviceId) ? DBNull.Value : deviceId.Trim());
        cmd.Parameters.AddWithValue("@id", peerId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateStatusAsync(
        long peerId,
        bool isOnline,
        int? latencyMs,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset attemptUtc,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE sync_peers
            SET is_online = @is_online,
                latency_ms = @latency_ms,
                last_error_code = @error_code,
                last_error_message = @error_msg,
                last_attempt_utc = @attempt_utc
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@is_online", isOnline ? 1 : 0);
        cmd.Parameters.AddWithValue("@latency_ms", (object?)latencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@error_code", (object?)errorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@error_msg", (object?)errorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@attempt_utc", attemptUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@id", peerId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(long peerId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sync_peers WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", peerId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _logger.LanPeerDeleted(peerId);
    }

    private static void BindPeerParameters(SqliteCommand cmd, LanPeer peer, string host, string protectedKey)
    {
        cmd.Parameters.AddWithValue("@device_name", peer.DeviceName);
        cmd.Parameters.AddWithValue("@device_id", string.IsNullOrWhiteSpace(peer.DeviceId) ? DBNull.Value : peer.DeviceId.Trim());
        cmd.Parameters.AddWithValue("@host", host);
        cmd.Parameters.AddWithValue("@port", peer.Port);
        cmd.Parameters.AddWithValue("@shared_key", protectedKey);
        cmd.Parameters.AddWithValue("@key_fingerprint", peer.KeyFingerprint);
        cmd.Parameters.AddWithValue("@direction", (int)peer.Direction);
        cmd.Parameters.AddWithValue("@is_enabled", peer.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@is_online", peer.IsOnline ? 1 : 0);
        cmd.Parameters.AddWithValue("@latency_ms", (object?)peer.LatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@last_error_code", (object?)peer.LastErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@last_error_message", (object?)peer.LastErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@last_attempt_utc", peer.LastAttemptUtc.HasValue
            ? peer.LastAttemptUtc.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
    }

    private LanPeer ReadPeer(SqliteDataReader reader)
    {
        return new LanPeer
        {
            Id = reader.GetInt64(0),
            DeviceName = reader.GetString(1),
            Host = reader.GetString(2),
            Port = reader.GetInt32(3),
            SharedKey = _secretProtector.Unprotect(reader.GetString(4)),
            KeyFingerprint = reader.GetString(5),
            Direction = (LanSyncDirection)reader.GetInt32(6),
            IsOnline = reader.GetInt32(7) != 0,
            LatencyMs = reader.IsDBNull(8) ? null : reader.GetInt32(8),
            LastErrorCode = reader.IsDBNull(9) ? null : reader.GetString(9),
            LastErrorMessage = reader.IsDBNull(10) ? null : reader.GetString(10),
            LastAttemptUtc = reader.IsDBNull(11)
                ? null
                : DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            DeviceId = reader.IsDBNull(13) ? null : reader.GetString(13),
            IsEnabled = reader.IsDBNull(14) || reader.GetInt32(14) != 0
        };
    }
}
