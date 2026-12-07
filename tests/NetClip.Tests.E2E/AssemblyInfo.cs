using Xunit;

// Real Windows desktop UI Automation shares OS focus, input queue, and clipboard.
// Serialize E2E tests within this assembly to guarantee deterministic execution.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
