namespace IDeviceStudio.Core.Devices;

/// <summary>What the app can currently do with a connected device.</summary>
public enum DeviceState
{
    /// <summary>Just attached, first lockdown query running.</summary>
    Connecting,

    /// <summary>Trusted: all values and services available.</summary>
    Ready,

    /// <summary>No pairing with this computer yet. Only public values (model, iOS version).</summary>
    NotPaired,

    /// <summary>The "Trust this computer?" dialog is showing on the device.</summary>
    WaitingForTrust,

    /// <summary>Device is locked with a passcode; it must be unlocked before it can be trusted.</summary>
    Locked,

    /// <summary>The user tapped "Don't Trust".</summary>
    PairingDenied,

    /// <summary>Lockdown could not be reached (see <see cref="DeviceSnapshot.Error"/>).</summary>
    Error,

    /// <summary>In Recovery ("Connect to computer" screen). Seen through libirecovery, no lockdown.</summary>
    Recovery,

    /// <summary>In DFU (black screen). Seen through libirecovery, no lockdown.</summary>
    Dfu,

    /// <summary>A restore is running (the device answers as "restored", not lockdown). Its UDID is a placeholder.</summary>
    Restoring,
}

/// <summary>Values libirecovery reports for a device in Recovery or DFU.</summary>
public sealed record RecoveryDetails
{
    /// <summary>Identifies the device permanently, like a UDID: never log it unredacted.</summary>
    public required ulong Ecid { get; init; }

    /// <summary>e.g. 0x8015 for A11.</summary>
    public required uint ChipId { get; init; }

    public required uint BoardId { get; init; }

    /// <summary>DFU through Apple's debug USB interface (KIS), seen on A16. Some actions are not available there.</summary>
    public bool IsKis { get; init; }

    /// <summary>Bootrom version (DFU only), e.g. "iBoot-3332.0.0.1.23".</summary>
    public string? BootromVersion { get; init; }
}

public enum DeviceConnection
{
    Usb,
    Network,
}

/// <summary>
/// Immutable summary of a device, cheap enough to refresh on every state change. Detail values
/// (serial, IMEI, battery …) are read on demand by the device info service, not kept here.
/// </summary>
public sealed record DeviceSnapshot
{
    public required string Udid { get; init; }

    public required DeviceConnection Connection { get; init; }

    public required DeviceState State { get; init; }

    /// <summary>e.g. iPhone10,1. Available without pairing.</summary>
    public string? ProductType { get; init; }

    public string? ProductVersion { get; init; }

    public string? BuildVersion { get; init; }

    /// <summary>User-chosen name. Personal data: show it, never log it.</summary>
    public string? DeviceName { get; init; }

    /// <summary>iPhone, iPad, iPod, Watch …</summary>
    public string? DeviceClass { get; init; }

    public string? HardwareModel { get; init; }

    /// <summary>Technical error text for <see cref="DeviceState.Error"/> (shown under "Show details").</summary>
    public string? Error { get; init; }

    /// <summary>Set for <see cref="DeviceState.Recovery"/> and <see cref="DeviceState.Dfu"/>, null otherwise.</summary>
    public RecoveryDetails? Recovery { get; init; }

    public bool IsTrusted => State == DeviceState.Ready;

    /// <summary>
    /// Recovery or DFU. <see cref="Udid"/> is then a key derived from the ECID (see
    /// <see cref="RecoveryKey"/>), not a real UDID: lockdown and usbmuxd do not know it.
    /// </summary>
    public bool IsInRecoveryOrDfu => State is DeviceState.Recovery or DeviceState.Dfu;

    /// <summary>Key of a Recovery/DFU device in <see cref="IDeviceManager.Devices"/>.</summary>
    public static string RecoveryKey(ulong ecid) => "ecid:" + ecid.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
}

public enum DeviceChangeKind
{
    Added,
    Updated,
    Removed,
}

public sealed class DeviceChangedEventArgs(DeviceChangeKind kind, DeviceSnapshot device) : EventArgs
{
    public DeviceChangeKind Kind { get; } = kind;

    /// <summary>The new snapshot (for <see cref="DeviceChangeKind.Removed"/>: the last known one).</summary>
    public DeviceSnapshot Device { get; } = device;
}

public enum PairingOutcome
{
    /// <summary>The device trusts this computer now.</summary>
    Paired,

    /// <summary>The user tapped "Don't Trust".</summary>
    Denied,

    /// <summary>No answer in time (dialog not confirmed, device stayed locked).</summary>
    TimedOut,

    /// <summary>Pairing failed or the device went away.</summary>
    Failed,

    /// <summary>Cancelled by the caller or app shutdown.</summary>
    Cancelled,
}

/// <summary>Tracks attached devices: normal mode via usbmuxd, Recovery and DFU via libirecovery.</summary>
public interface IDeviceManager : IAsyncDisposable
{
    /// <summary>Current devices, in attach order. Thread-safe, immutable snapshot.</summary>
    IReadOnlyList<DeviceSnapshot> Devices { get; }

    /// <summary>
    /// Raised on a background thread, in order. UI code must marshal to the UI thread and must
    /// not block the handler.
    /// </summary>
    event EventHandler<DeviceChangedEventArgs>? DeviceChanged;

    /// <summary>Subscribes to usbmuxd and libirecovery. Already attached devices are reported as added.</summary>
    void Start();

    /// <summary>Queries the device again, e.g. after the user tapped "Trust".</summary>
    void Refresh(string udid);

    /// <summary>
    /// Shows "Trust This Computer?" on the device and waits for the answer. Only on explicit user
    /// request. The device state follows along (WaitingForTrust, Locked, Ready, PairingDenied).
    /// </summary>
    Task<PairingOutcome> PairAsync(string udid, CancellationToken cancellationToken = default);
}
