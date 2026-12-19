using System.Text;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Devices.Info;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Tests;

public sealed class DeviceInfoMappingTests
{
    [Theory]
    [InlineData("YES", FindMyStatus.On)]
    [InlineData("NO", FindMyStatus.Off)]
    [InlineData("YES\0", FindMyStatus.On)]
    [InlineData("maybe", FindMyStatus.Unknown)]
    public void Find_my_flag_is_parsed(string raw, FindMyStatus expected)
        => Assert.Equal(expected, LockdownDeviceInfoService.ReadFindMy(Global(nvram: Dict(("fm-activation-locked", Data(raw))))));

    [Fact]
    public void Missing_nvram_means_unknown_not_off()
    {
        Assert.Equal(FindMyStatus.Unknown, LockdownDeviceInfoService.ReadFindMy(null));
        Assert.Equal(FindMyStatus.Unknown, LockdownDeviceInfoService.ReadFindMy(Global()));
        Assert.Equal(FindMyStatus.Unknown, LockdownDeviceInfoService.ReadFindMy(Global(nvram: Dict(("auto-boot", Data("true"))))));
    }

    [Fact]
    public void Values_are_mapped()
    {
        var global = Global(
            ("SerialNumber", new PlistString("F00TESTSERIAL")),
            ("ModelNumber", new PlistString("MQ6G2")),
            ("RegionInfo", new PlistString("ZD/A")),
            ("ActivationState", new PlistString("Activated")));
        var disk = Dict(("TotalDiskCapacity", new PlistInteger(64_000_000_000)), ("TotalDataAvailable", new PlistInteger(14_000_000_000)));
        var battery = Dict(("BatteryCurrentCapacity", new PlistInteger(85)), ("BatteryIsCharging", new PlistBoolean(true)));

        var details = LockdownDeviceInfoService.Map(global, disk, battery);

        Assert.Equal("F00TESTSERIAL", details.SerialNumber);
        Assert.Equal("MQ6G2ZD/A", details.FullModelNumber);
        Assert.Equal(50_000_000_000, details.StorageUsed);
        Assert.Equal(85, details.BatteryLevel);
        Assert.True(details.BatteryCharging);
        Assert.Null(details.Imei);
    }

    [Fact]
    public void Missing_domains_leave_fields_empty()
    {
        var details = LockdownDeviceInfoService.Map(Global(), null, null);
        Assert.Null(details.StorageTotal);
        Assert.Null(details.StorageUsed);
        Assert.Null(details.BatteryLevel);
        Assert.Equal(FindMyStatus.Unknown, details.FindMy);
    }

    [Fact]
    public void Battery_registry_is_mapped_and_health_capped()
    {
        var registry = Dict(
            ("CycleCount", new PlistInteger(512)),
            ("DesignCapacity", new PlistInteger(1821)),
            ("NominalChargeCapacity", new PlistInteger(1530)),
            ("AppleRawMaxCapacity", new PlistInteger(1600)),
            ("Temperature", new PlistInteger(2950)));

        var details = LockdownDeviceInfoService.ApplyBattery(new DeviceDetails(), registry);

        Assert.Equal(512, details.BatteryCycleCount);
        Assert.Equal(1530, details.BatteryFullChargeCapacity);
        Assert.Equal(84, details.BatteryHealthPercent);
        Assert.Equal(29.5, details.BatteryTemperatureCelsius);

        var fresh = LockdownDeviceInfoService.ApplyBattery(new DeviceDetails(), Dict(("DesignCapacity", new PlistInteger(1821)), ("AppleRawMaxCapacity", new PlistInteger(1900))));
        Assert.Equal(100, fresh.BatteryHealthPercent);
    }

    [Fact]
    public void Power_source_and_port_are_read_from_the_registry()
    {
        // Shape seen on iPhone XR, iOS 18.7: connected to a computer's USB port.
        var battery = Dict(
            ("ExternalConnected", new PlistBoolean(true)),
            ("IsCharging", new PlistBoolean(true)),
            ("AdapterDetails", Dict(
                ("Description", new PlistString("usb host")),
                ("Watts", new PlistInteger(3)),
                ("AdapterVoltage", new PlistInteger(5000)),
                ("Current", new PlistInteger(500)),
                ("IsWireless", new PlistBoolean(false)))));
        var usb = Dict(("ParentPortTypeDescription", new PlistString("Lightning")), ("GenerationDescription", new PlistString("USB 2.0")));

        var power = LockdownDeviceInfoService.ApplyPower(new DeviceDetails(), battery, usb).Power;

        Assert.NotNull(power);
        Assert.Equal("Lightning", power.PortType);
        Assert.Equal("USB 2.0", power.UsbGeneration);
        Assert.Equal("usb host", power.AdapterKind);
        Assert.Equal(3, power.AdapterWatts);
        Assert.Equal(5000, power.AdapterVoltageMillivolts);
        Assert.Equal(500, power.AdapterCurrentMilliamps);
        Assert.False(power.IsWireless);
        Assert.True(power.IsCharging);
    }

    [Fact]
    public void Ios12_lightning_controller_without_description_means_lightning()
    {
        // iPhone 6, iOS 12.5: AppleTriStarBuiltIn exists but carries no PortTypeDescription.
        var controller = Dict(("IOClass", new PlistString("AppleTriStarBuiltIn")));

        Assert.Equal("Lightning", LockdownDeviceInfoService.ApplyPower(new DeviceDetails(), null, controller).Power?.PortType);
        Assert.Null(LockdownDeviceInfoService.ApplyPower(new DeviceDetails(), null, Dict(("IOClass", new PlistString("IOAccessoryDock0PinBuiltin")))).Power?.PortType);
    }

    [Fact]
    public void No_power_source_hides_stale_adapter_details()
    {
        var battery = Dict(("ExternalConnected", new PlistBoolean(false)), ("AdapterDetails", Dict(("Description", new PlistString("usb brick")))));

        var power = LockdownDeviceInfoService.ApplyPower(new DeviceDetails(), battery, null).Power;

        Assert.NotNull(power);
        Assert.Null(power.AdapterKind);
        Assert.Null(power.PortType);
        Assert.Null(LockdownDeviceInfoService.ApplyPower(new DeviceDetails(), null, null).Power);
    }

    [Fact]
    public void Ios27_battery_values_are_read_from_battery_data()
    {
        // Shape seen on iPhone 14 Pro, iOS 27.2: capacities in BatteryData, no temperature.
        var registry = Dict(
            ("CycleCount", new PlistInteger(1041)),
            ("CurrentCapacity", new PlistInteger(71)),
            ("BatteryData", Dict(
                ("DesignCapacity", new PlistInteger(3181)),
                ("NominalChargeCapacity", new PlistInteger(2408)),
                ("AppleRawMaxCapacity", new PlistInteger(2485)))));

        var details = LockdownDeviceInfoService.ApplyBattery(new DeviceDetails(), registry);

        Assert.Equal(1041, details.BatteryCycleCount);
        Assert.Equal(3181, details.BatteryDesignCapacity);
        Assert.Equal(2408, details.BatteryFullChargeCapacity);
        Assert.Equal(76, details.BatteryHealthPercent);
        Assert.Null(details.BatteryTemperatureCelsius);
        Assert.Equal(3181, LockdownDeviceInfoService.GetBatteryValue(registry, "DesignCapacity"));
    }

    [Fact]
    public void Missing_battery_registry_leaves_health_unknown()
    {
        var details = LockdownDeviceInfoService.ApplyBattery(new DeviceDetails(), null);
        Assert.Null(details.BatteryHealthPercent);
        Assert.Null(details.BatteryCycleCount);
    }

    private static PlistData Data(string ascii) => new(Encoding.ASCII.GetBytes(ascii));

    private static PlistDict Dict(params (string Key, PlistValue Value)[] items)
    {
        var dict = new OrderedDictionary<string, PlistValue>();
        foreach (var (key, value) in items)
        {
            dict.Add(key, value);
        }

        return new PlistDict(dict);
    }

    private static PlistDict Global(params (string Key, PlistValue Value)[] items) => Dict(items);

    private static PlistDict Global(PlistDict nvram) => Dict(("NonVolatileRAM", nvram));
}
