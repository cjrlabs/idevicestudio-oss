using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Core.Tests;

public sealed class DfuGuideTests
{
    [Theory]
    [InlineData("iPhone7,2", DfuLayout.HomeButton)] // iPhone 6
    [InlineData("iPhone8,4", DfuLayout.HomeButton)] // SE 1st gen
    [InlineData("iPhone9,3", DfuLayout.VolumeDown)] // iPhone 7
    [InlineData("iPhone10,1", DfuLayout.SideButton)] // iPhone 8
    [InlineData("iPhone12,8", DfuLayout.SideButton)] // SE 2nd gen
    [InlineData("iPhone15,2", DfuLayout.SideButton)] // 14 Pro
    [InlineData("iPod9,1", DfuLayout.HomeButton)]
    [InlineData("iPad5,1", DfuLayout.HomeButton)] // mini 4
    [InlineData("iPad7,11", DfuLayout.HomeButton)] // iPad 7th gen
    [InlineData("iPad8,1", DfuLayout.TopButton)] // Pro 11" 2018
    [InlineData("iPad11,1", DfuLayout.HomeButton)] // mini 5
    [InlineData("iPad12,1", DfuLayout.HomeButton)] // iPad 9th gen
    [InlineData("iPad13,1", DfuLayout.TopButton)] // Air 4
    [InlineData("iPad13,4", DfuLayout.TopButton)] // Pro 11" M1
    [InlineData("iPad14,1", DfuLayout.TopButton)] // mini 6
    public void Layout_by_product_type(string productType, DfuLayout expected)
        => Assert.Equal(expected, DfuGuide.LayoutFor(productType));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Watch6,1")]
    [InlineData("AppleTV11,1")]
    [InlineData("iPhone")]
    public void Unknown_devices_have_no_layout(string? productType)
        => Assert.Null(DfuGuide.LayoutFor(productType));

    [Fact]
    public void Every_sequence_ends_waiting_for_dfu()
    {
        foreach (var layout in Enum.GetValues<DfuLayout>())
        {
            var steps = DfuGuide.StepsFor(layout);
            Assert.Equal(DfuStepEnd.Disconnect, steps[0].EndsOn);
            Assert.Equal(DfuStepEnd.Dfu, steps[^1].EndsOn);
            Assert.False(steps[^1].Held.HasFlag(DeviceButtons.Power));
        }
    }
}
