using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public sealed record ExportedAutoRule(
    string Name,
    AutoRuleConditionType ConditionType,
    string Pattern,
    string? SourceAppFilter,
    string TargetGroupName,
    bool IsEnabled,
    int Priority);

public sealed record ImportedSettingsPackage(
    AppSettings Settings,
    IReadOnlyList<ExportedAutoRule> AutoRules);

public interface IDataTransferService
{
    Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default);
    Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default);
    Task<int> ExportZipAsync(string zipFilePath, CancellationToken ct = default);
    Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default);
    Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default);
    Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default);
    Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default);

    async Task<ImportedSettingsPackage?> ImportSettingsPackageJsonAsync(string filePath, CancellationToken ct = default)
    {
        var settings = await ImportSettingsJsonAsync(filePath, ct).ConfigureAwait(false);
        return settings is null ? null : new ImportedSettingsPackage(settings, Array.Empty<ExportedAutoRule>());
    }
}
