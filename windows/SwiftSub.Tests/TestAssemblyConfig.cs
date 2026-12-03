using Xunit;

// Several tests in this assembly boot real RustEngineClient instances (with local HTTP servers,
// SQLite WAL files, and worker threads) and FfiStressAndLeakTests samples process-wide OS
// HandleCount and PrivateMemorySize64 deltas. Running test collections sequentially eliminates
// cross-test handle/memory noise and port contention on slower CI runners.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
