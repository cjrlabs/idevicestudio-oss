using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Devices.Tests;

public sealed class DeviceCatalogTests
{
    private static readonly DeviceCatalog s_catalog = new();

    // The devices we have tested on hardware so far.
    [Theory]
    [InlineData("iPhone7,2", "iPhone 6", "iPhone 6", "A8")]
    [InlineData("iPhone10,1", "iPhone 8 (CDMA)", "iPhone 8", "A11")]
    [InlineData("iPad11,2", "iPad mini (5th generation) Wi-Fi + Cellular", "iPad mini (5th generation)", "A12")]
    public void Known_devices_resolve(string productType, string name, string shortName, string chip)
    {
        var info = s_catalog.Find(productType);
        Assert.NotNull(info);
        Assert.Equal(name, info.Name);
        Assert.Equal(shortName, info.ShortName);
        Assert.Equal(chip, info.Chip);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("iPhone99,9")]
    public void Unknown_product_type_returns_null(string? productType)
        => Assert.Null(s_catalog.Find(productType));

    [Fact]
    public void Database_covers_iphone_ipad_and_ipod_with_readable_short_names()
    {
        Assert.True(s_catalog.Count > 150);
        Assert.NotNull(s_catalog.Find("iPhone1,1"));
        Assert.NotNull(s_catalog.Find("iPod9,1"));

        // Short names never keep carrier or connectivity variants.
        foreach (var id in new[] { "iPhone3,1", "iPhone3,3", "iPhone11,4", "iPad2,2", "iPad4,3", "iPad8,4" })
        {
            var shortName = s_catalog.Find(id)!.ShortName;
            Assert.DoesNotContain("GSM", shortName, StringComparison.Ordinal);
            Assert.DoesNotContain("CDMA", shortName, StringComparison.Ordinal);
            Assert.DoesNotContain("Wi-Fi", shortName, StringComparison.Ordinal);
            Assert.DoesNotContain("China", shortName, StringComparison.Ordinal);
            Assert.DoesNotContain("TB)", shortName, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(15_989_000_000L, 16)]   // iPhone 6, 16 GB
    [InlineData(64_000_000_000L, 64)]   // iPhone 8, 64 GB
    [InlineData(255_870_000_000L, 256)]
    [InlineData(1_000_000_000_000L, 1024)]
    public void Capacity_is_rounded_to_marketing_size(long totalBytes, int expected)
        => Assert.Equal(expected, new DeviceDetails { StorageTotal = totalBytes }.CapacityGigabytes);
}
