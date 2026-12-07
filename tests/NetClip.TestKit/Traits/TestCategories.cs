namespace NetClip.TestKit.Traits;

/// <summary>
/// Standardized xUnit [Trait(TestCategories.Key, ...)] category constants for layered execution and CI filtering.
/// </summary>
public static class TestCategories
{
    public const string Key = "Category";

    public const string Unit = "Unit";
    public const string Integration = "Integration";
    public const string Security = "Security";
    public const string Property = "Property";
    public const string Snapshot = "Snapshot";
    public const string Ui = "Ui";
    public const string E2E = "E2E";
    public const string Architecture = "Architecture";
    public const string Compliance = "Compliance";
    public const string PlatformWindows = "PlatformWindows";
    public const string Robustness = "Robustness";
    public const string Performance = "Performance";
}
