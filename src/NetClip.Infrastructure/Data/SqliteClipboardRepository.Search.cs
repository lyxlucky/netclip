using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed partial class SqliteClipboardRepository
{
    private static bool MatchesCaseSensitiveReader(string search, SqliteDataReader reader)
    {
        for (var col = 1; col <= 5; col++)
        {
            if (!reader.IsDBNull(col))
            {
                var val = reader.GetString(col);
                if (!string.IsNullOrEmpty(val) && val.Contains(search, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private Regex? TryCompileSearchRegex(string pattern, bool caseSensitive)
    {
        var baseOptions = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new Regex(pattern, baseOptions | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250));
        }
        catch (NotSupportedException)
        {
            try
            {
                return new Regex(pattern, baseOptions, TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException ex)
            {
                _logger.ClipboardRegexSearchFallback(caseSensitive, pattern.Length, ex.Message);
                return null;
            }
        }
        catch (ArgumentException ex)
        {
            _logger.ClipboardRegexSearchFallback(caseSensitive, pattern.Length, ex.Message);
            return null;
        }
    }

    private bool MatchesRegexReader(Regex regex, SqliteDataReader reader, long entryId)
    {
        try
        {
            for (var col = 1; col <= 5; col++)
            {
                if (!reader.IsDBNull(col))
                {
                    var val = reader.GetString(col);
                    if (!string.IsNullOrEmpty(val) && regex.IsMatch(val))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            _logger.ClipboardRegexSearchTimeout(entryId);
            return false;
        }
    }

    private static async Task<IReadOnlyList<ClipboardEntry>> LoadEntriesByIdsInOrderAsync(
        SqliteConnection conn,
        List<long> orderedIds,
        CancellationToken ct)
    {
        var byId = new Dictionary<long, ClipboardEntry>(orderedIds.Count);
        const int batchSize = 500;
        for (var start = 0; start < orderedIds.Count; start += batchSize)
        {
            var count = Math.Min(batchSize, orderedIds.Count - start);
            await using var batchCmd = conn.CreateCommand();
            var placeholders = new string[count];
            for (var i = 0; i < count; i++)
            {
                var pName = $"@id{i}";
                placeholders[i] = pName;
                batchCmd.Parameters.AddWithValue(pName, orderedIds[start + i]);
            }

            batchCmd.CommandText = $"SELECT {EntryColumns} FROM clipboard_entries e LEFT JOIN clip_groups g ON g.id = e.group_id WHERE e.id IN ({string.Join(",", placeholders)});";
            await using var reader = await batchCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var entry = ReadEntry(reader);
                byId[entry.Id] = entry;
            }
        }

        var ordered = new List<ClipboardEntry>(orderedIds.Count);
        foreach (var id in orderedIds)
        {
            if (byId.TryGetValue(id, out var entry))
            {
                ordered.Add(entry);
            }
        }

        return ordered;
    }

    public async Task<IReadOnlyList<string>> GetTopSourceAppsAsync(int maxCount = 12, CancellationToken ct = default)
    {
        var clampedMax = Math.Clamp(maxCount, 1, 50);
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT source_app
            FROM clipboard_entries
            WHERE source_app IS NOT NULL AND source_app != ''
            GROUP BY source_app COLLATE NOCASE
            ORDER BY COUNT(*) DESC, MAX(last_used_at_utc) DESC
            LIMIT @limit;
            """;
        // Request a small buffer over clampedMax so rare whitespace-only/untrimmed legacy values can be filtered cleanly
        cmd.Parameters.AddWithValue("@limit", clampedMax + 8);

        var apps = new List<string>(clampedMax);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false) && apps.Count < clampedMax)
        {
            var app = reader.GetString(0).Trim();
            if (!string.IsNullOrEmpty(app) && seen.Add(app))
            {
                apps.Add(app);
            }
        }

        return apps;
    }
}
