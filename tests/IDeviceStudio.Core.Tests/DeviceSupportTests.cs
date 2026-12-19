using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Core.Tests;

public sealed class DeviceSupportTests
{
    [Theory]
    [InlineData("3.1.3", true)]
    [InlineData("5.1.1", true)]
    [InlineData("6.1.6", false)]
    [InlineData("27.2", false)]
    [InlineData("26", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("beta", false)]
    public void JudgesMinimumVersion(string? version, bool below)
        => Assert.Equal(below, DeviceSupport.IsBelowMinimum(version));
}
