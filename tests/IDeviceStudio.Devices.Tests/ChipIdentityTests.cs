using IDeviceStudio.Devices.Info;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Tests;

public sealed class ChipIdentityTests
{
    [Fact]
    public void Maps_lockdown_values()
    {
        var global = Dict(("UniqueChipID", new PlistInteger(1234567890123)), ("ChipID", new PlistInteger(0x8015)), ("BoardId", new PlistInteger(2)), ("HardwareModel", new PlistString("D20AP")));
        var chip = LockdownDeviceInfoService.MapChipIdentity(global);
        Assert.NotNull(chip);
        Assert.Equal(1234567890123UL, chip.Ecid);
        Assert.Equal(0x8015u, chip.ChipId);
        Assert.Equal(2u, chip.BoardId);
        Assert.Equal("D20AP", chip.HardwareModel);
    }

    [Fact]
    public void Missing_ecid_gives_null()
        => Assert.Null(LockdownDeviceInfoService.MapChipIdentity(Dict(("ChipID", new PlistInteger(0x8015)), ("BoardId", new PlistInteger(2)))));

    private static PlistDict Dict(params (string Key, PlistValue Value)[] items)
    {
        var dict = new OrderedDictionary<string, PlistValue>();
        foreach (var (key, value) in items)
        {
            dict.Add(key, value);
        }

        return new PlistDict(dict);
    }
}
