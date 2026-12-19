using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Core.Tests;

public sealed class DevicePortsTests
{
    [Theory]
    [InlineData("iPhone1,1", true)]
    [InlineData("iPhone4,1", true)]
    [InlineData("iPhone5,2", false)]
    [InlineData("iPad2,4", true)]
    [InlineData("iPad2,5", false)] // iPad mini 1: Lightning
    [InlineData("iPad3,3", true)]
    [InlineData("iPad3,4", false)] // iPad 4: Lightning
    [InlineData("iPod4,1", true)]
    [InlineData("iPod5,1", false)]
    [InlineData("iPhone18,1", false)]
    [InlineData(null, false)]
    [InlineData("garbage", false)]
    public void DetectsDockConnector(string? productType, bool expected)
        => Assert.Equal(expected, DevicePorts.HasDockConnector(productType));
}
