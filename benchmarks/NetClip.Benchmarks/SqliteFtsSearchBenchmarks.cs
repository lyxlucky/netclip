using BenchmarkDotNet.Attributes;
using Microsoft.Data.Sqlite;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;

namespace NetClip.Benchmarks;

[MemoryDiagnoser]
public class SqliteFtsSearchBenchmarks
{
    private string _tempDir = string.Empty;
    private SqliteClipboardRepository _repo = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_BenchFts_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "bench.db"), pooling: true);
        _repo = new SqliteClipboardRepository(factory);
        _repo.InitializeAsync().GetAwaiter().GetResult();

        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 3000; i++)
        {
            var text = i % 10 == 0
                ? $"中文三元组高性能检索样本 #{i} Avalonia Fluent 工作台剪贴板同步"
                : $"Sample developer clipboard entry #{i} with dotnet build and SQLite WAL FTS5";
            _repo.UpsertAsync(new ClipboardEntry
            {
                ContentType = ClipboardContentType.Text,
                SemanticKind = SemanticClipKind.Text,
                ContentHash = ContentHashHelper.ComputeTextHash(text),
                TextContent = text,
                PreviewText = text,
                ByteSize = text.Length,
                SourceApp = "Code.exe",
                CreatedAtUtc = now.AddSeconds(-i),
                LastUsedAtUtc = now.AddSeconds(-i)
            }).GetAwaiter().GetResult();
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Benchmark]
    public Task<IReadOnlyList<ClipboardEntry>> Search_Chinese_Trigram_Fts5()
        => _repo.QueryAsync(new ClipboardQuery { SearchText = "高性能检索", Limit = 50 });

    [Benchmark]
    public Task<IReadOnlyList<ClipboardEntry>> Search_English_Fts5()
        => _repo.QueryAsync(new ClipboardQuery { SearchText = "SQLite WAL", Limit = 50 });
}
