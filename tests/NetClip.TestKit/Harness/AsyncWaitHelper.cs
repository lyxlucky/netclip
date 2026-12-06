using System.Diagnostics;

namespace NetClip.TestKit.Harness;

/// <summary>
/// Deterministic polling helpers to avoid brittle fixed Task.Delay calls in async and UI tests.
/// </summary>
public static class AsyncWaitHelper
{
    public static async Task<bool> WaitUntilAsync(
        Func<bool> predicate,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        Action? pump = null,
        CancellationToken ct = default)
    {
        var maxWait = timeout ?? TimeSpan.FromSeconds(5);
        var interval = pollInterval ?? TimeSpan.FromMilliseconds(15);
        var sw = Stopwatch.StartNew();

        while (sw.Elapsed < maxWait)
        {
            pump?.Invoke();
            if (predicate())
            {
                return true;
            }

            await Task.Delay(interval, ct);
        }

        pump?.Invoke();
        return predicate();
    }

    public static async Task EnsureUntilAsync(
        Func<bool> predicate,
        string failureMessage,
        TimeSpan? timeout = null,
        Action? pump = null,
        CancellationToken ct = default)
    {
        var satisfied = await WaitUntilAsync(predicate, timeout, pump: pump, ct: ct);
        if (!satisfied)
        {
            throw new TimeoutException(failureMessage);
        }
    }
}
