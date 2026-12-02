using SwiftSub.Native;
using SwiftSub.Native.Models;
using Xunit;

namespace SwiftSub.Tests;

/// <summary>
/// Live integration tests loading the real compiled <c>swiftsub_ffi.dll</c> via UniFFI 0.32.
/// </summary>
public sealed class FfiRoundtripTests
{
    [Fact]
    public void RealDll_ReturnsCoreVersionAndRegionCount()
    {
        using var client = new RustEngineClient();

        var version = client.GetCoreVersion();
        var info = client.GetRuntimeInfo();

        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.Equal(version, info.CoreVersion);
        Assert.Equal(18u, info.SupportedRegionCount);
    }

    [Fact]
    public void RealDll_MapsValidationErrorToTypedException()
    {
        using var client = new RustEngineClient();

        var pong = client.PingErrorMapping(triggerValidationError: false);
        Assert.StartsWith("pong:", pong, StringComparison.Ordinal);

        var ex = Assert.Throws<SwiftSubEngineException>(
            () => client.PingErrorMapping(triggerValidationError: true));

        Assert.Equal(EngineErrorKind.Validation, ex.Kind);
        Assert.Equal("ping", ex.Field);
        Assert.Equal(1u, ex.Line);
        Assert.Contains("simulated", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
