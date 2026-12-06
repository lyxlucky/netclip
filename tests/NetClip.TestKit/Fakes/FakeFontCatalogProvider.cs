using NetClip.App.Services;

namespace NetClip.TestKit.Fakes;

/// <summary>
/// Deterministic in-memory IFontCatalogProvider avoiding OS font enumeration flakiness in tests.
/// </summary>
public sealed class FakeFontCatalogProvider : IFontCatalogProvider
{
    private readonly IReadOnlyList<FontFamilyDescriptor> _families;

    public int CallCount { get; private set; }

    public FakeFontCatalogProvider(IReadOnlyList<FontFamilyDescriptor> families)
    {
        _families = families;
    }

    public static FakeFontCatalogProvider CreateDefault()
        => new(
        [
            new FontFamilyDescriptor("Segoe UI Variable", IsMonospace: false, SupportsCjk: false),
            new FontFamilyDescriptor("Inter", IsMonospace: false, SupportsCjk: false),
            new FontFamilyDescriptor("Microsoft YaHei UI", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("Noto Sans SC", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("Cascadia Mono", IsMonospace: true, SupportsCjk: false),
            new FontFamilyDescriptor("Consolas", IsMonospace: true, SupportsCjk: false),
            new FontFamilyDescriptor("JetBrains Mono", IsMonospace: true, SupportsCjk: false)
        ]);

    public Task<IReadOnlyList<FontFamilyDescriptor>> GetInstalledFamiliesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CallCount++;
        return Task.FromResult(_families);
    }
}
