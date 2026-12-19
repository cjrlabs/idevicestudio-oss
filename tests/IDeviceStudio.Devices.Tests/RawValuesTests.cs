using IDeviceStudio.Core.Devices;
using IDeviceStudio.Devices.Info;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Tests;

public sealed class RawValuesTests
{
    [Fact]
    public void Flatten_NestsKeysAndFormatsValues()
    {
        var root = new PlistDict(new OrderedDictionary<string, PlistValue>
        {
            ["ProductType"] = new PlistString("iPhone15,2"),
            ["PasswordProtected"] = new PlistBoolean(true),
            ["NonVolatileRAM"] = new PlistDict(new OrderedDictionary<string, PlistValue>
            {
                ["auto-boot"] = new PlistData(new byte[] { 0x74, 0x72, 0x75, 0x65 }),
            }),
            ["SupportedDeviceFamilies"] = new PlistArray([new PlistInteger(1), new PlistInteger(2)]),
            ["Big"] = new PlistData(new byte[100]),
        });

        var values = new List<RawDeviceValue>();
        LockdownDeviceInfoService.Flatten("Global", null, root, values);

        Assert.Contains(new RawDeviceValue("Global", "ProductType", "iPhone15,2"), values);
        Assert.Contains(new RawDeviceValue("Global", "PasswordProtected", "true"), values);
        Assert.Contains(new RawDeviceValue("Global", "NonVolatileRAM/auto-boot", "74727565"), values);
        Assert.Contains(new RawDeviceValue("Global", "SupportedDeviceFamilies[1]", "2"), values);
        Assert.EndsWith("… (100 bytes)", values.Single(v => v.Key == "Big").Value, StringComparison.Ordinal);
    }
}
