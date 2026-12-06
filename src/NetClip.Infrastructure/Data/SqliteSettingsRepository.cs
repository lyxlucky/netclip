using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private const string SettingsKey = "app_settings_v1";
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ISecretProtector _secretProtector;
    private readonly ILogger<SqliteSettingsRepository> _logger;

    public SqliteSettingsRepository(
        SqliteConnectionFactory connectionFactory,
        ISecretProtector? secretProtector = null,
        ILogger<SqliteSettingsRepository>? logger = null)
    {
        _connectionFactory = connectionFactory;
        _secretProtector = secretProtector ?? NullSecretProtector.Instance;
        _logger = logger ?? NullLogger<SqliteSettingsRepository>.Instance;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct, _logger).ConfigureAwait(false);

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
            var loaded = JsonSerializer.Deserialize<AppSettings>(raw) ?? new AppSettings();
            loaded = UnprotectSecrets(loaded);

            if (loaded.IgnoredApps is null || loaded.CustomPasteRules is null || loaded.UrlPreviewIgnoredDomains is null)
            {
                var defaults = new AppSettings();
                loaded = loaded with
                {
                    IgnoredApps = loaded.IgnoredApps ?? defaults.IgnoredApps,
                    CustomPasteRules = loaded.CustomPasteRules ?? defaults.CustomPasteRules,
                    UrlPreviewIgnoredDomains = loaded.UrlPreviewIgnoredDomains ?? defaults.UrlPreviewIgnoredDomains
                };
            }

            return loaded;
        }
        catch (JsonException ex)
        {
            _logger.SettingsJsonCorruptedFallback(ex);
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await SchemaMigrator.MigrateAsync(conn, ct, _logger).ConfigureAwait(false);

        var toPersist = ProtectSecrets(settings);

        var json = JsonSerializer.Serialize(toPersist);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_settings (key, value) VALUES (@key, @value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@key", SettingsKey);
        cmd.Parameters.AddWithValue("@value", json);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _logger.SettingsSaved(
            settings.LogLevel.ToString(),
            settings.LanSyncEnabled,
            settings.CaptureEnabled,
            Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
    }

    private AppSettings ProtectSecrets(AppSettings settings) => settings with
    {
        LanSyncSharedKey = ProtectIfNotEmpty(settings.LanSyncSharedKey),
        BaiduOcrApiKey = ProtectIfNotEmpty(settings.BaiduOcrApiKey),
        BaiduOcrSecretKey = ProtectIfNotEmpty(settings.BaiduOcrSecretKey),
        TencentOcrSecretId = ProtectIfNotEmpty(settings.TencentOcrSecretId),
        TencentOcrSecretKey = ProtectIfNotEmpty(settings.TencentOcrSecretKey),
        AliyunOcrAccessKeyId = ProtectIfNotEmpty(settings.AliyunOcrAccessKeyId),
        AliyunOcrAccessKeySecret = ProtectIfNotEmpty(settings.AliyunOcrAccessKeySecret)
    };

    private AppSettings UnprotectSecrets(AppSettings settings) => settings with
    {
        LanSyncSharedKey = UnprotectIfNotEmpty(settings.LanSyncSharedKey),
        BaiduOcrApiKey = UnprotectIfNotEmpty(settings.BaiduOcrApiKey),
        BaiduOcrSecretKey = UnprotectIfNotEmpty(settings.BaiduOcrSecretKey),
        TencentOcrSecretId = UnprotectIfNotEmpty(settings.TencentOcrSecretId),
        TencentOcrSecretKey = UnprotectIfNotEmpty(settings.TencentOcrSecretKey),
        AliyunOcrAccessKeyId = UnprotectIfNotEmpty(settings.AliyunOcrAccessKeyId),
        AliyunOcrAccessKeySecret = UnprotectIfNotEmpty(settings.AliyunOcrAccessKeySecret)
    };

    private string ProtectIfNotEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : _secretProtector.Protect(value);

    private string UnprotectIfNotEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : _secretProtector.Unprotect(value);
}
