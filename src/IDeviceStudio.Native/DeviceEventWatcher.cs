using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>enum idevice_event_type.</summary>
public enum DeviceEventType
{
    Added = 1,
    Removed = 2,
    Paired = 3,
}

public sealed class DeviceEventArgs(DeviceEventType type, string udid, ConnectionType connection) : EventArgs
{
    public DeviceEventType Type { get; } = type;

    public string Udid { get; } = udid;

    public ConnectionType Connection { get; } = connection;
}

/// <summary>
/// usbmuxd add/remove/paired events. Existing devices are reported as "Added" right after
/// subscribing. <see cref="DeviceChanged"/> is raised on a libimobiledevice thread.
/// </summary>
/// <remarks>
/// libusbmuxd reports a synthetic "Removed" for every device while unsubscribing (on the thread
/// calling Dispose). Those are dropped: no events are raised once <see cref="Dispose"/> started.
/// </remarks>
public sealed unsafe class DeviceEventWatcher : IDisposable
{
    private GCHandle _self;
    private nint _context;
    private volatile bool _disposed;

    private DeviceEventWatcher()
    {
    }

    public event EventHandler<DeviceEventArgs>? DeviceChanged;

    /// <summary>Exceptions thrown by <see cref="DeviceChanged"/> handlers; they never reach native code.</summary>
    public event EventHandler<Exception>? HandlerFailed;

    /// <summary>Creates the watcher; attach handlers, then call <see cref="Start"/>.</summary>
    public static DeviceEventWatcher Create() => new();

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_context != 0)
        {
            return;
        }

        _self = GCHandle.Alloc(this);
        var error = LibIMobileDevice.idevice_events_subscribe(out _context, &OnEvent, GCHandle.ToIntPtr(_self));
        if (error != IDeviceError.Success)
        {
            _self.Free();
            _context = 0;
            throw new IDeviceException(error, "idevice_events_subscribe");
        }
    }

    /// <summary>Must not be called from a <see cref="DeviceChanged"/> handler (it joins the event thread).</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_context != 0)
        {
            _ = LibIMobileDevice.idevice_events_unsubscribe(_context);
            _context = 0;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(LibIMobileDevice.IDeviceEvent* e, nint userData)
    {
        if (e == null || userData == 0
            || GCHandle.FromIntPtr(userData).Target is not DeviceEventWatcher watcher
            || watcher._disposed)
        {
            return;
        }

        var udid = Marshal.PtrToStringUTF8(e->Udid);
        if (string.IsNullOrEmpty(udid))
        {
            return;
        }

        try
        {
            watcher.DeviceChanged?.Invoke(watcher, new DeviceEventArgs(e->Event, udid, e->ConnType));
        }
#pragma warning disable CA1031 // An exception must never unwind into native code.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            watcher.HandlerFailed?.Invoke(watcher, ex);
        }
    }
}
