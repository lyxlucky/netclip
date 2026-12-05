using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IDataTransferService
{
    Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default);
    Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default);
    Task<int> ExportZipAsync(string zipFilePath, CancellationToken ct = default);
    Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default);
    Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default);
    Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default);
    Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default);
}
