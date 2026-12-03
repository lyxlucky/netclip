using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private const string SettingsKey = "app_settings_v1";
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteSettingsRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = @key;";
        cmd.Parameters.AddWithValue("@key", SettingsKey);
        var raw = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(raw) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct).ConfigureAwait(false);

        var json = JsonSerializer.Serialize(settings);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_settings (key, value) VALUES (@key, @value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@key", SettingsKey);
        cmd.Parameters.AddWithValue("@value", json);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
