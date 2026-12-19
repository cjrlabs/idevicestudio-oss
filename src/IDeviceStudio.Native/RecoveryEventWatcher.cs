using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

public sealed class RecoveryDeviceEventArgs(bool added, RecoveryDeviceInfo device) : EventArgs
{
    /// <summary>True for attach, false for detach.</summary>
    public bool Added { get; } = added;

    public RecoveryDeviceInfo Device { get; } = device;
}

/// <summary>
/// Attach/detach of devices in Recovery or DFU (libirecovery; usbmuxd does not see them). Present
/// devices are reported as added right after subscribing. <see cref="DeviceChanged"/> is raised on a
/// libirecovery thread that holds an internal lock: handlers must return quickly and must not call
/// libirecovery.
/// </summary>
public sealed unsafe class RecoveryEventWatcher : IDisposable
{
    private GCHandle _self;
    private nint _context;
    private volatile bool _disposed;

    private RecoveryEventWatcher()
    {
    }

    public event EventHandler<RecoveryDeviceEventArgs>? DeviceChanged;

    /// <summary>Exceptions thrown by <see cref="DeviceChanged"/> handlers; they never reach native code.</summary>
    public event EventHandler<Exception>? HandlerFailed;

    /// <summary>Creates the watcher; attach handlers, then call <see cref="Start"/>.</summary>
    public static RecoveryEventWatcher Create() => new();

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_context != 0)
        {
            return;
        }

        _self = GCHandle.Alloc(this);
        var error = LibIRecovery.irecv_device_event_subscribe(out _context, &OnEvent, GCHandle.ToIntPtr(_self));
        if (error != RecoveryError.Success)
        {
            _self.Free();
            _context = 0;
            throw new RecoveryException(error, "irecv_device_event_subscribe");
        }
    }

    /// <summary>Must not be called from a <see cref="DeviceChanged"/> handler (the callback lock is held there).</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_context != 0)
        {
            _ = LibIRecovery.irecv_device_event_unsubscribe(_context);
            _context = 0;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(LibIRecovery.IRecvDeviceEvent* e, nint userData)
    {
        if (e == null || e->DeviceInfo == null || userData == 0
            || GCHandle.FromIntPtr(userData).Target is not RecoveryEventWatcher watcher
            || watcher._disposed)
        {
            return;
        }

        try
        {
            var info = RecoveryInfoReader.Read(e->DeviceInfo, e->Mode);
            if (info.Ecid == 0)
            {
                return;
            }

            watcher.DeviceChanged?.Invoke(watcher, new RecoveryDeviceEventArgs(e->Type == LibIRecovery.IRecvDeviceEventType.Add, info));
        }
#pragma warning disable CA1031 // An exception must never unwind into native code.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            watcher.HandlerFailed?.Invoke(watcher, ex);
        }
    }
}
