using Microsoft.Data.Sqlite;

namespace NetClip.Infrastructure.Data;

public sealed class SqliteConnectionFactory
{
    public string DatabasePath { get; }
    private readonly string _connectionString;
    private readonly SemaphoreSlim _walInitGate = new(1, 1);
    private volatile bool _walInitialized;

    public SqliteConnectionFactory(string databasePath, bool pooling = true)
    {
        DatabasePath = databasePath;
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
        await connection.OpenAsync(ct).ConfigureAwait(false);

        if (!_walInitialized)
        {
            await _walInitGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_walInitialized)
                {
                    await using var walCmd = connection.CreateCommand();
                    walCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
                    await walCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    _walInitialized = true;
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
}
