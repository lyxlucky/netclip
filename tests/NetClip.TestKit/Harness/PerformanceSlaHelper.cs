using System.Diagnostics;
using NetClip.Core.Models;

namespace NetClip.TestKit.Harness;

/// <summary>
/// Decouples wall-clock latency SLAs from Coverlet IL instrumentation and interactive debugging
/// so coverage runs never flake under 4x-6x instrumentation overhead while uninstrumented runs
/// (including <c>-Category Performance</c>) enforce every latency budget strictly.
/// Deterministic resource invariants (memory allocation caps, early-abort byte bounds, LRU limits)
/// should always be asserted directly regardless of instrumentation.
/// </summary>
public static class PerformanceSlaHelper
{
    public const string CoverageEnvVar = "NETCLIP_COVERAGE_RUN";

    private static readonly Lazy<bool> DetectedCoverletTracker = new(DetectCoverletInstrumentation);

    public static bool IsCoverageOrDebugInstrumented =>
        Debugger.IsAttached ||
        string.Equals(Environment.GetEnvironmentVariable(CoverageEnvVar), "1", StringComparison.Ordinal) ||
        DetectedCoverletTracker.Value;

    public static void EnforceMaxMilliseconds(
        double actualMs,
        double maxMs,
        string metricName,
        Action<string>? log = null)
    {
        if (IsCoverageOrDebugInstrumented)
        {
            log?.Invoke($"[SLA-INFO/COVERAGE] {metricName}: {actualMs:F2}ms (uninstrumented budget < {maxMs:F0}ms)");
            return;
        }

        if (actualMs >= maxMs)
        {
            throw new InvalidOperationException(
                $"Performance SLA exceeded for {metricName}: {actualMs:F2}ms >= {maxMs:F0}ms (uninstrumented budget).");
        }
    }

    public static void EnforceMaxMicroseconds(
        double actualUs,
        double maxUs,
        string metricName,
        Action<string>? log = null)
    {
        if (IsCoverageOrDebugInstrumented)
        {
            log?.Invoke($"[SLA-INFO/COVERAGE] {metricName}: {actualUs:F1}us (uninstrumented budget < {maxUs:F0}us)");
            return;
        }

        if (actualUs >= maxUs)
        {
            throw new InvalidOperationException(
                $"Performance SLA exceeded for {metricName}: {actualUs:F1}us >= {maxUs:F0}us (uninstrumented budget).");
        }
    }

    private static bool DetectCoverletInstrumentation()
    {
        try
        {
            // Coverlet injects Coverlet.Core.Instrumentation.Tracker.<Assembly> types into instrumented assemblies
            var coreTypes = typeof(ClipboardEntry).Assembly.GetTypes();
            foreach (var type in coreTypes)
            {
                if (type.Namespace is not null &&
                    type.Namespace.StartsWith("Coverlet.Core.Instrumentation", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }
}
