using System.Text;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Info;

/// <summary>Detail values via lockdownd: global domain, disk usage and battery domains.</summary>
public sealed class LockdownDeviceInfoService : IDeviceInfoService
{
    internal const string DiskUsageDomain = "com.apple.disk_usage";
    internal const string BatteryDomain = "com.apple.mobile.battery";
    internal const string BackupDomain = "com.apple.mobile.backup";

    public Task<DeviceDetails> ReadDetailsAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(() => Read(udid), cancellationToken);
    }

    /// <summary>Lockdown domains worth showing; unknown ones on a device just answer with an error.</summary>
    internal static readonly string[] RawDomains =
    [
        DiskUsageDomain, BatteryDomain, BackupDomain, "com.apple.international", "com.apple.mobile.iTunes",
        "com.apple.mobile.wireless_lockdown", "com.apple.mobile.data_sync", "com.apple.mobile.tethered_sync",
        "com.apple.mobile.mobile_application_usage", "com.apple.mobile.software_behavior", "com.apple.mobile.restriction",
        "com.apple.mobile.sync_data_class", "com.apple.mobile.chaperone", "com.apple.mobile.internal",
        "com.apple.mobile.lockdown_cache", "com.apple.PurpleBuddy", "com.apple.fmip", "com.apple.Accessibility",
        "com.apple.mobile.debug", "com.apple.xcode.developerdomain", "com.apple.iqagent",
    ];

    public Task<IReadOnlyList<RawDeviceValue>> ReadAllValuesAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run<IReadOnlyList<RawDeviceValue>>(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                LockdownClient lockdown;
                try
                {
                    lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                }
                catch (LockdownException ex) when (ex.Error.IsPairingProblem())
                {
                    throw new InvalidOperationException("The device does not trust this computer.", ex);
                }

                var values = new List<RawDeviceValue>();
                using (lockdown)
                {
                    Flatten("Global", null, lockdown.GetValue(), values);
                    foreach (var domain in RawDomains)
                    {
                        if (TryDomain(lockdown, domain) is { Items.Count: > 0 } dict)
                        {
                            Flatten(domain, null, dict, values);
                        }
                    }
                }

                if (TryBatteryRegistry(device, out _) is { } battery)
                {
                    Flatten("IORegistry " + (battery.GetString("IOClass") ?? "battery"), null, battery, values);
                }

                return values;
            },
            cancellationToken);
    }

    /// <summary>Nested dictionaries become "a/b" keys; arrays "a[0]". Long data is shortened.</summary>
    internal static void Flatten(string source, string? path, PlistValue? value, List<RawDeviceValue> into)
    {
        switch (value)
        {
            case null:
                return;
            case PlistDict dict:
                foreach (var (key, item) in dict.Items)
                {
                    Flatten(source, path is null ? key : path + "/" + key, item, into);
                }

                return;
            case PlistArray array when array.Items.Count > 0 && array.Items.Count <= 64:
                for (var i = 0; i < array.Items.Count; i++)
                {
                    Flatten(source, (path ?? string.Empty) + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]", array.Items[i], into);
                }

                return;
        }

        into.Add(new RawDeviceValue(source, path ?? "(value)", Format(value)));
    }

    private static string Format(PlistValue value) => value switch
    {
        PlistString s => s.Value,
        PlistBoolean b => b.Value ? "true" : "false",
        PlistInteger i => i.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PlistReal r => r.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PlistDate d => d.Value.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        PlistData data => data.Value.Length <= 64
            ? Convert.ToHexString(data.Value.Span)
            : Convert.ToHexString(data.Value.Span[..64]) + string.Create(System.Globalization.CultureInfo.InvariantCulture, $"… ({data.Value.Length} bytes)"),
        PlistArray array => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{array.Items.Count} items]"),
        PlistUid uid => uid.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => string.Empty,
    };

    public Task<ChipIdentity> ReadChipIdentityAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                LockdownClient lockdown;
                try
                {
                    lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                }
                catch (LockdownException ex) when (ex.Error.IsPairingProblem())
                {
                    throw new InvalidOperationException("The device does not trust this computer.", ex);
                }

                using (lockdown)
                {
                    return MapChipIdentity(lockdown.GetValue() as PlistDict)
                        ?? throw new InvalidOperationException("Lockdown did not report UniqueChipID, ChipID and BoardId.");
                }
            },
            cancellationToken);
    }

    internal static ChipIdentity? MapChipIdentity(PlistDict? global)
        => global?.GetInt64("UniqueChipID") is > 0 and { } ecid
            && global.GetInt64("ChipID") is > 0 and <= uint.MaxValue and { } chip
            && global.GetInt64("BoardId") is >= 0 and <= uint.MaxValue and { } board
                ? new ChipIdentity((ulong)ecid, (uint)chip, (uint)board, global.GetString("HardwareModel"))
                : null;

    private static DeviceDetails Read(string udid)
    {
        using var device = NativeDevice.Open(udid);
        LockdownClient lockdown;
        try
        {
            lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
        }
        catch (LockdownException ex) when (ex.Error.IsPairingProblem())
        {
            throw new InvalidOperationException("The device does not trust this computer.", ex);
        }

        DeviceDetails details;
        using (lockdown)
        {
            var global = lockdown.GetValue() as PlistDict;
            var disk = TryDomain(lockdown, DiskUsageDomain);
            var battery = TryDomain(lockdown, BatteryDomain);
            details = Map(global, disk, battery) with
            {
                // Missing key: encryption was never switched on.
                BackupWillEncrypt = TryDomain(lockdown, BackupDomain) is { } backup ? backup.GetBoolean("WillEncrypt") ?? false : null,
                JailbreakSigns = FindJailbreakSigns(device, lockdown),
            };
        }

        var registry = TryBatteryRegistry(device, out var needsUnlock);
        var port = needsUnlock ? null : TryPortRegistry(device);
        return ApplyPower(ApplyBattery(details, registry), registry, port) with { BatteryDetailsNeedUnlock = needsUnlock };
    }

    /// <summary>
    /// IORegistry entry holding the battery gauge, by iOS generation. Same keys in both.
    /// AppleSmartBattery: iOS 16 (iPhone 8). AppleARMPMUCharger: iOS 12 (iPhone 6), where
    /// AppleSmartBattery does not exist.
    /// </summary>
    internal static readonly string[] BatteryEntryNames = ["AppleSmartBattery", "AppleARMPMUCharger"];

    // Battery health is optional: a failing diagnostics service must not hide the other details.
    private static PlistDict? TryBatteryRegistry(NativeDevice device, out bool needsUnlock)
    {
        needsUnlock = false;
        DiagnosticsRelayClient diagnostics;
        try
        {
            diagnostics = DiagnosticsRelayClient.Start(device, LockdownProbe.Label);
        }
        catch (LockdownException ex)
        {
            // Before the first unlock after a restart, lockdown refuses every service.
            needsUnlock = ex.Error == LockdownError.PasswordProtected;
            return null;
        }
        catch (DiagnosticsRelayException)
        {
            return null;
        }

        using (diagnostics)
        {
            foreach (var name in BatteryEntryNames)
            {
                try
                {
                    // An unknown entry answers with an error, not an empty result: try the next name.
                    if (diagnostics.QueryIORegistryEntry(name, null) is { } entry && GetBatteryValue(entry, "DesignCapacity") is not null)
                    {
                        return entry;
                    }
                }
                catch (DiagnosticsRelayException)
                {
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Port entries, each on its own diagnostics connection: on iOS 27 (iPhone 14 Pro) IOPortTransportStateUSB fails
    /// and leaves the connection unusable. IOPortTransportStateUSB (iOS 18) has the port type and USB generation;
    /// the Lightning controller entry (AppleTriStarBuiltIn, also matches Hydra/Kraken) has at least the port type.
    /// </summary>
    internal static readonly string[] PortEntryClasses = ["IOPortTransportStateUSB", "AppleTriStarBuiltIn"];

    /// <summary>
    /// The Lightning controller drivers (TriStar, Hydra, Kraken) only exist on Lightning devices. iOS 12 (iPhone 6) has
    /// the entry but no PortTypeDescription.
    /// </summary>
    internal static string? LightningFromController(PlistDict entry)
        => entry.GetString("IOClass") is { } ioClass
            && (ioClass.StartsWith("AppleTriStar", StringComparison.Ordinal) || ioClass.StartsWith("AppleHydra", StringComparison.Ordinal) || ioClass.StartsWith("AppleKraken", StringComparison.Ordinal))
            ? "Lightning"
            : null;

    private static PlistDict? TryPortRegistry(NativeDevice device)
    {
        foreach (var className in PortEntryClasses)
        {
            try
            {
                using var diagnostics = DiagnosticsRelayClient.Start(device, LockdownProbe.Label);
                if (diagnostics.QueryIORegistryEntry(null, className) is { } entry
                    && (entry.GetString("ParentPortTypeDescription") ?? entry.GetString("PortTypeDescription") ?? LightningFromController(entry)) is not null)
                {
                    return entry;
                }
            }
            catch (Exception ex) when (ex is DiagnosticsRelayException or LockdownException)
            {
            }
        }

        return null;
    }

    /// <summary>
    /// Top level first (iOS 12–18), then the BatteryData sub-dictionary: on iOS 27 (iPhone 14 Pro) the
    /// capacities moved there; only CycleCount stayed on top.
    /// </summary>
    internal static long? GetBatteryValue(PlistDict entry, string key)
        => entry.GetInt64(key) ?? (entry["BatteryData"] as PlistDict)?.GetInt64(key);

    internal static DeviceDetails ApplyBattery(DeviceDetails details, PlistDict? registry)
    {
        if (registry is null)
        {
            return details;
        }

        var full = Positive(GetBatteryValue(registry, "NominalChargeCapacity")) ?? Positive(GetBatteryValue(registry, "AppleRawMaxCapacity"));
        return details with
        {
            BatteryCycleCount = GetBatteryValue(registry, "CycleCount") is { } cycles and >= 0 and < 100_000 ? (int)cycles : null,
            BatteryDesignCapacity = Positive(GetBatteryValue(registry, "DesignCapacity")),
            BatteryFullChargeCapacity = full,
            // Reported in hundredths of a degree Celsius. iOS 27 (iPhone 14 Pro) no longer reports it.
            BatteryTemperatureCelsius = GetBatteryValue(registry, "Temperature") is { } t and > 0 and < 10_000 ? t / 100.0 : null,
        };

        static int? Positive(long? value) => value is > 0 and < 100_000 ? (int)value : null;
    }

    internal static DeviceDetails ApplyPower(DeviceDetails details, PlistDict? battery, PlistDict? usbTransport)
    {
        if (battery is null && usbTransport is null)
        {
            return details;
        }

        var adapter = battery?["AdapterDetails"] as PlistDict;
        var external = battery?.GetBoolean("ExternalConnected") ?? battery?.GetBoolean("AppleRawExternalConnected");
        return details with
        {
            Power = new PowerConnection(
                PortType: NonEmpty(usbTransport?.GetString("ParentPortTypeDescription") ?? usbTransport?.GetString("PortTypeDescription"))
                    ?? (usbTransport is null ? null : LightningFromController(usbTransport)),
                UsbGeneration: NonEmpty(usbTransport?.GetString("GenerationDescription")),
                AdapterKind: external == false ? null : NonEmpty(adapter?.GetString("Description")),
                AdapterWatts: Positive(adapter?.GetInt64("Watts"), 1000),
                AdapterVoltageMillivolts: Positive(adapter?.GetInt64("AdapterVoltage"), 100_000),
                AdapterCurrentMilliamps: Positive(adapter?.GetInt64("Current"), 100_000),
                IsWireless: adapter?.GetBoolean("IsWireless") == true,
                AdapterName: NonEmpty(adapter?.GetString("Name")),
                AdapterManufacturer: NonEmpty(adapter?.GetString("Manufacturer")),
                ExternalConnected: external,
                IsCharging: battery?.GetBoolean("IsCharging")),
        };

        static int? Positive(long? value, int max) => value is > 0 and { } v && v < max ? (int)v : null;
        static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    // Optional domains: a missing one only leaves its fields empty.
    /// <summary>Package managers and jailbreak tools as installed apps (bundle ID → shown name).</summary>
    internal static readonly IReadOnlyDictionary<string, string> JailbreakApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["com.saurik.Cydia"] = "Cydia",
        ["org.coolstar.SileoStore"] = "Sileo",
        ["org.coolstar.sileo"] = "Sileo",
        ["xyz.willy.Zebra"] = "Zebra",
        ["me.apptapp.installer"] = "Installer",
        ["com.opa334.TrollStore"] = "TrollStore",
        ["com.opa334.Dopamine"] = "Dopamine",
        ["com.opa334.Dopamine.roothide"] = "Dopamine (RootHide)",
        ["com.serena.palera1nLoader"] = "palera1n",
        ["com.tigisoftware.Filza"] = "Filza",
        ["science.xnu.undecimus"] = "unc0ver",
        ["org.coolstar.electra1141"] = "Electra",
        ["com.electrateam.chimera"] = "Chimera",
        ["kr.xsf1re.checkra1n"] = "checkra1n",
    };

    /// <summary>Best effort: any failure yields "no signs", the details must not fail because of it.</summary>
    private static List<string> FindJailbreakSigns(NativeDevice device, LockdownClient lockdown)
    {
        var signs = new List<string>();
        try
        {
            using var proxy = InstallationProxyClient.Start(device, lockdown);
            foreach (var app in proxy.Browse("Any", ["CFBundleIdentifier"]))
            {
                if (app.GetString("CFBundleIdentifier") is { } id && JailbreakApps.TryGetValue(id, out var name) && !signs.Contains(name))
                {
                    signs.Add(name);
                }
            }
        }
        catch (Exception ex) when (ex is LockdownException or InstProxyException)
        {
            // Unknown, not "clean": the list stays as far as it got.
        }

        // afc2 = full file system over USB; only jailbreaks install it.
        if (lockdown.CanStartService("com.apple.afc2"))
        {
            signs.Add("afc2");
        }

        return signs;
    }

    private static PlistDict? TryDomain(LockdownClient lockdown, string domain)
    {
        try
        {
            return lockdown.GetValue(domain) as PlistDict;
        }
        catch (LockdownException)
        {
            return null;
        }
    }

    internal static DeviceDetails Map(PlistDict? global, PlistDict? disk, PlistDict? battery) => new()
    {
        SerialNumber = global?.GetString("SerialNumber"),
        Imei = global?.GetString("InternationalMobileEquipmentIdentity"),
        Imei2 = global?.GetString("InternationalMobileEquipmentIdentity2"),
        ModelNumber = global?.GetString("ModelNumber"),
        RegionInfo = global?.GetString("RegionInfo"),
        ActivationState = global?.GetString("ActivationState"),
        WifiAddress = global?.GetString("WiFiAddress"),
        BluetoothAddress = global?.GetString("BluetoothAddress"),
        StorageTotal = disk?.GetInt64("TotalDiskCapacity"),
        StorageAvailable = disk?.GetInt64("TotalDataAvailable"),
        BatteryLevel = battery?.GetInt64("BatteryCurrentCapacity") is { } level and >= 0 and <= 100 ? (int)level : null,
        BatteryCharging = battery?.GetBoolean("BatteryIsCharging"),
        FindMy = ReadFindMy(global),
    };

    /// <summary>
    /// NVRAM flag <c>fm-activation-locked</c> (ASCII YES/NO, iOS 16+ verified; absent on iOS 12).
    /// Anything else is <see cref="FindMyStatus.Unknown"/>, never "off".
    /// </summary>
    internal static FindMyStatus ReadFindMy(PlistDict? global)
    {
        if (global?["NonVolatileRAM"] is not PlistDict nvram || nvram["fm-activation-locked"] is not PlistData raw)
        {
            return FindMyStatus.Unknown;
        }

        return Encoding.ASCII.GetString(raw.Value.Span).TrimEnd('\0').Trim() switch
        {
            "YES" => FindMyStatus.On,
            "NO" => FindMyStatus.Off,
            _ => FindMyStatus.Unknown,
        };
    }
}
