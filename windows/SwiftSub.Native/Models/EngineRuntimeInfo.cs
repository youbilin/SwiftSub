namespace SwiftSub.Native.Models;

/// <summary>
/// Runtime metadata reported by the Rust <c>swiftsub-core</c> / <c>swiftsub-engine</c> crates.
/// </summary>
public sealed record EngineRuntimeInfo(
    string CoreVersion,
    uint SupportedRegionCount);
