using IDeviceStudio.Core.Devices;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Management;

internal enum AttachEvent
{
    Added,
    Removed,
    Paired,
}

internal readonly record struct DeviceEvent(AttachEvent Kind, string Udid, DeviceConnection Connection);

/// <summary>Source of attach/detach events (usbmuxd in production, fakes in tests).</summary>
internal interface IDeviceEventSource : IDisposable
{
    /// <summary>May be raised on any thread. Handlers must not block or dispose the source.</summary>
    event Action<DeviceEvent>? EventReceived;

    void Start();
}

/// <summary>Result of querying a device's lockdownd.</summary>
internal sealed record ProbeResult(
    DeviceState State,
    string? ProductType = null,
    string? ProductVersion = null,
    string? BuildVersion = null,
    string? DeviceName = null,
    string? DeviceClass = null,
    string? HardwareModel = null,
    string? Error = null);

/// <summary>Reads the summary values of one device. Blocking native work runs inside.</summary>
internal interface IDeviceProbe
{
    Task<ProbeResult> ProbeAsync(string udid, CancellationToken cancellationToken);
}

/// <summary>One pairing attempt's result.</summary>
internal enum PairStep
{
    Paired,
    DialogShown,
    Locked,
    Denied,
    Failed,
}

/// <summary>Performs a single lockdownd pair request (native in production, fake in tests).</summary>
internal interface IDevicePairer
{
    Task<PairStep> TryPairAsync(string udid, CancellationToken cancellationToken);
}

/// <summary>A device appeared in or left Recovery/DFU.</summary>
internal readonly record struct RecoveryEvent(bool Added, RecoveryDeviceInfo Device);

/// <summary>Source of Recovery/DFU attach/detach events (libirecovery in production, fakes in tests).</summary>
internal interface IRecoveryEventSource : IDisposable
{
    /// <summary>May be raised on any thread. Handlers must not block or dispose the source.</summary>
    event Action<RecoveryEvent>? EventReceived;

    void Start();
}
