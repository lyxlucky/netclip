using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Logging;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteConnectionFactory
{
    public string DatabasePath { get; }
    private readonly string _connectionString;
    private readonly bool _pooling;
    private readonly ILogger<SqliteConnectionFactory> _logger;
    private readonly SemaphoreSlim _walInitGate = new(1, 1);
    private volatile bool _walInitialized;

    public SqliteConnectionFactory(
        string databasePath,
        bool pooling = true,
        ILogger<SqliteConnectionFactory>? logger = null)
    {
        DatabasePath = databasePath;
        _pooling = pooling;
        _logger = logger ?? NullLogger<SqliteConnectionFactory>.Instance;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            ForeignKeys = true,
            DefaultTimeout = 5,
            Pooling = pooling
        };
        _connectionString = builder.ToString();
    }

    public static string GetDefaultDataDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "NetClip");
    }

    public async Task<SqliteConnection> CreateOpenConnectionAsync(CancellationToken ct = default)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            _logger.SqliteConnectionOpenFailed(ex, LogCorrelation.FileNameOnly(DatabasePath), ex.SqliteErrorCode);
            connection.Dispose();
            throw;
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        try
        {
            if (!_walInitialized)
            {
                await _walInitGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (!_walInitialized)
                    {
                        var sw = Stopwatch.GetTimestamp();
                        await using var walCmd = connection.CreateCommand();
                        walCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
                        await walCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        _walInitialized = true;
                        _logger.SqliteWalInitialized(
                            LogCorrelation.FileNameOnly(DatabasePath),
                            _pooling,
                            Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
                        return connection;
                    }
                }
                finally
                {
                    _walInitGate.Release();
                }
            }

            await using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
            await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
