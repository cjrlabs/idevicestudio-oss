namespace IDeviceStudio.Core.Devices;

/// <summary>Find My / Activation Lock as read locally. Read-only, never changed by the app.</summary>
public enum FindMyStatus
{
    /// <summary>Not readable (e.g. iOS 12, value missing). Never treat as "off".</summary>
    Unknown,
    Off,
    On,
}

/// <summary>
/// Detail values of a trusted device, read on demand. Serial number and IMEI are personal data:
/// show them, never log them, send them to an API only on an explicit user action.
/// </summary>
public sealed record DeviceDetails
{
    public string? SerialNumber { get; init; }

    public string? Imei { get; init; }

    public string? Imei2 { get; init; }

    /// <summary>Order number without region, e.g. MQ6G2.</summary>
    public string? ModelNumber { get; init; }

    /// <summary>Region suffix, e.g. ZD/A.</summary>
    public string? RegionInfo { get; init; }

    /// <summary>Raw lockdown value: Activated, Unactivated, FactoryActivated …</summary>
    public string? ActivationState { get; init; }

    public string? WifiAddress { get; init; }

    public string? BluetoothAddress { get; init; }

    /// <summary>Whole flash size in bytes (what the box says, decimal GB).</summary>
    public long? StorageTotal { get; init; }

    public long? StorageAvailable { get; init; }

    /// <summary>0–100.</summary>
    public int? BatteryLevel { get; init; }

    public bool? BatteryCharging { get; init; }

    /// <summary>Charge cycles from the IORegistry (AppleSmartBattery).</summary>
    public int? BatteryCycleCount { get; init; }

    /// <summary>Capacity when new, mAh.</summary>
    public int? BatteryDesignCapacity { get; init; }

    /// <summary>Current full-charge capacity, mAh (NominalChargeCapacity, else AppleRawMaxCapacity).</summary>
    public int? BatteryFullChargeCapacity { get; init; }

    public double? BatteryTemperatureCelsius { get; init; }

    /// <summary>
    /// The battery gauge (diagnostics service) refused because the device was not unlocked since its last
    /// restart. Cycles, capacity and temperature follow after the first unlock.
    /// </summary>
    public bool BatteryDetailsNeedUnlock { get; init; }

    /// <summary>
    /// Full-charge vs. design capacity in percent, capped at 100. An estimate: Apple's own
    /// "Maximum Capacity" in Settings uses its own model and can differ by a few percent.
    /// </summary>
    public int? BatteryHealthPercent => BatteryFullChargeCapacity is { } full && BatteryDesignCapacity is > 0 and { } design
        ? (int)Math.Min(100, Math.Round(100.0 * full / design))
        : null;

    public FindMyStatus FindMy { get; init; }

    /// <summary>Port and power source, read from the IORegistry with the battery values. Null when not readable.</summary>
    public PowerConnection? Power { get; init; }

    /// <summary>Backup encryption is on for this device (lockdown com.apple.mobile.backup / WillEncrypt).</summary>
    public bool? BackupWillEncrypt { get; init; }

    /// <summary>Signs of a jailbreak (known package manager bundle IDs, "afc2" service). Empty = none found, not proof of a stock device.</summary>
    public IReadOnlyList<string> JailbreakSigns { get; init; } = [];

    public string? FullModelNumber => ModelNumber is null ? null : ModelNumber + RegionInfo;

    public long? StorageUsed => StorageTotal is { } total && StorageAvailable is { } free ? Math.Max(0, total - free) : null;

    /// <summary>Capacity as sold (16, 64, 256 … GB), derived from <see cref="StorageTotal"/>. No database needed.</summary>
    public int? CapacityGigabytes => StorageTotal is > 0 and { } total ? NearestMarketingSize(total) : null;

    private static readonly int[] s_marketingSizes = [4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048];

    // The device reports roughly the nominal size in decimal bytes; pick the closest size on a log scale.
    private static int NearestMarketingSize(long bytes)
    {
        var gb = bytes / 1_000_000_000.0;
        return s_marketingSizes.MinBy(size => Math.Abs(Math.Log(gb / size)));
    }
}

/// <summary>
/// What the device is connected to and how it is powered. From the battery entry (AdapterDetails, ExternalConnected,
/// IsCharging) and IOPortTransportStateUSB. Adapter serial numbers are never read.
/// </summary>
/// <param name="PortType">"Lightning", "USB-C" … as the device names it.</param>
/// <param name="UsbGeneration">"USB 2.0", "USB 3.1" …</param>
/// <param name="AdapterKind">Raw AdapterDetails Description, e.g. "usb host", "usb brick", "pd charger".</param>
/// <param name="AdapterWatts">Negotiated power in watts.</param>
/// <param name="AdapterVoltageMillivolts">Charging voltage.</param>
/// <param name="AdapterCurrentMilliamps">Current limit.</param>
/// <param name="IsWireless">Powered wirelessly (Qi, MagSafe).</param>
/// <param name="AdapterName">Name the charger reports (Power Delivery chargers), e.g. "20W USB-C Power Adapter".</param>
/// <param name="AdapterManufacturer">Manufacturer the charger reports.</param>
/// <param name="ExternalConnected">A power source is connected.</param>
/// <param name="IsCharging">The battery is being charged.</param>
public sealed record PowerConnection(
    string? PortType,
    string? UsbGeneration,
    string? AdapterKind,
    int? AdapterWatts,
    int? AdapterVoltageMillivolts,
    int? AdapterCurrentMilliamps,
    bool IsWireless,
    string? AdapterName,
    string? AdapterManufacturer,
    bool? ExternalConnected,
    bool? IsCharging);

/// <summary>One raw value for the expert view. Contains personal data (serial, IMEI …): show and export, never log.</summary>
/// <param name="Source">Lockdown domain ("Global", "com.apple.disk_usage" …) or IORegistry entry.</param>
/// <param name="Key">Key path inside the source, nested keys joined with "/".</param>
/// <param name="Value">Display text; data shown as hex (shortened).</param>
public sealed record RawDeviceValue(string Source, string Key, string Value);

/// <summary>Reads <see cref="DeviceDetails"/> from a trusted device.</summary>
public interface IDeviceInfoService
{
    /// <summary>Every value lockdown and the battery IORegistry entry report, flattened. Requires pairing.</summary>
    Task<IReadOnlyList<RawDeviceValue>> ReadAllValuesAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>Requires pairing. Throws <see cref="InvalidOperationException"/> when not trusted.</summary>
    Task<DeviceDetails> ReadDetailsAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>ECID, chip and board of a trusted device in normal mode (Recovery/DFU devices carry them in their snapshot).</summary>
    /// <exception cref="InvalidOperationException">Not trusted, or lockdown did not report the values.</exception>
    Task<ChipIdentity> ReadChipIdentityAsync(string udid, CancellationToken cancellationToken = default);
}

/// <summary>What TSS needs to sign for one specific device.</summary>
/// <param name="Ecid">Identifies the device permanently: never log it, send it to Apple only on explicit user action.</param>
/// <param name="ChipId">e.g. 0x8015.</param>
/// <param name="BoardId">e.g. 0x02.</param>
/// <param name="HardwareModel">Board config, e.g. d20ap; null if unknown.</param>
public sealed record ChipIdentity(ulong Ecid, uint ChipId, uint BoardId, string? HardwareModel);

/// <summary>Restart, shut down, enter/leave Recovery. Only on explicit user action.</summary>
public interface IDevicePowerService
{
    /// <summary>Trusted devices only. The device disconnects right after; the device manager reports it as removed.</summary>
    Task RestartAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>Trusted devices only.</summary>
    Task ShutdownAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>
    /// Trusted devices only. Reboots into Recovery; nothing is erased. The normal entry goes away and a
    /// Recovery entry appears (7 s to over a minute later, seen on A8–A16).
    /// </summary>
    /// <returns>The device's ECID (to find its Recovery entry), or null if lockdown did not report it.</returns>
    Task<ulong?> EnterRecoveryAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>
    /// Boots a device in <see cref="DeviceState.Recovery"/> normally again. Not possible in DFU: that needs
    /// a forced restart on the device itself.
    /// </summary>
    Task ExitRecoveryAsync(ulong ecid, CancellationToken cancellationToken = default);
}
