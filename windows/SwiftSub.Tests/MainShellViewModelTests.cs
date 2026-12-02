using SwiftSub.Native;
using SwiftSub.ViewModels;
using Xunit;

namespace SwiftSub.Tests;

public sealed class MainShellViewModelTests
{
    [Fact]
    public void Constructor_LoadsRuntimeInfoFromMockEngine()
    {
        var mock = new MockEngineClient
        {
            CoreVersion = "2.0.0-test",
            SupportedRegionCount = 18,
        };

        var vm = new MainShellViewModel(mock);

        Assert.False(vm.HasError);
        Assert.Equal("2.0.0-test", vm.CoreVersion);
        Assert.Equal(18u, vm.SupportedRegionCount);
        Assert.Contains("2.0.0-test", vm.StatusMessage);
    }

    [Fact]
    public void RunErrorMappingCheck_CapturesValidationException()
    {
        var mock = new MockEngineClient();
        var vm = new MainShellViewModel(mock);

        vm.RunErrorMappingCheckCommand.Execute(null);

        Assert.False(vm.HasError);
        Assert.Contains("Field=ping", vm.StatusMessage);
        Assert.Contains("Line=1", vm.StatusMessage);
    }
}
