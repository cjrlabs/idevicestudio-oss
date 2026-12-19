using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>enum idevice_connection_type.</summary>
public enum ConnectionType
{
    Usbmuxd = 1,
    Network = 2,
}

/// <summary>enum idevice_options.</summary>
[Flags]
public enum DeviceLookup
{
    Default = 0,
    Usbmux = 1 << 1,
    Network = 1 << 2,
    PreferNetwork = 1 << 3,
}

/// <summary>A device as reported by usbmuxd.</summary>
public readonly record struct AttachedDevice(string Udid, ConnectionType Connection);

/// <summary>An opened idevice_t (normal mode, via usbmuxd).</summary>
public sealed class NativeDevice : IDisposable
{
    private NativeDevice(IDeviceSafeHandle handle, string udid)
    {
        Handle = handle;
        Udid = udid;
    }

    public string Udid { get; }

    internal IDeviceSafeHandle Handle { get; }

    /// <summary>
    /// Lists devices known to usbmuxd (on Windows: Apple Mobile Device Service).
    /// </summary>
    /// <exception cref="IDeviceException">
    /// <see cref="IDeviceError.NoDevice"/> when usbmuxd itself is not reachable.
    /// </exception>
    public static unsafe IReadOnlyList<AttachedDevice> List()
    {
        var error = LibIMobileDevice.idevice_get_device_list_extended(out var list, out var count);
        if (error != IDeviceError.Success)
        {
            throw new IDeviceException(error, "idevice_get_device_list_extended");
        }

        try
        {
            var result = new List<AttachedDevice>(count);
            var entries = (LibIMobileDevice.IDeviceInfo**)list;
            for (var i = 0; i < count; i++)
            {
                var udid = Marshal.PtrToStringUTF8(entries[i]->Udid);
                if (!string.IsNullOrEmpty(udid))
                {
                    result.Add(new AttachedDevice(udid, entries[i]->ConnType));
                }
            }

            return result;
        }
        finally
        {
            _ = LibIMobileDevice.idevice_device_list_extended_free(list);
        }
    }

    public static NativeDevice Open(string udid, DeviceLookup lookup = DeviceLookup.Usbmux)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);

        var error = LibIMobileDevice.idevice_new_with_options(out var handle, udid, lookup);
        if (error != IDeviceError.Success)
        {
            handle.Dispose();
            throw new IDeviceException(error, "idevice_new_with_options");
        }

        return new NativeDevice(handle, udid);
    }

    public void Dispose() => Handle.Dispose();
}
