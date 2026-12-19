using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>
/// Raw bindings for libimobiledevice (include/libimobiledevice/libimobiledevice.h and lockdown.h
/// of the pinned commit). Keep enum values and struct layouts in sync with those headers.
/// </summary>
internal static unsafe partial class LibIMobileDevice
{
    internal const string Name = "libimobiledevice-1.0";

    /// <summary>struct idevice_info.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct IDeviceInfo
    {
        public nint Udid;
        public ConnectionType ConnType;
        public nint ConnData;
    }

    /// <summary>idevice_event_t.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct IDeviceEvent
    {
        public DeviceEventType Event;
        public nint Udid;
        public ConnectionType ConnType;
    }

    // --- libimobiledevice.h ---

    [LibraryImport(Name)]
    internal static partial void idevice_set_debug_level(int level);

    [LibraryImport(Name)]
    internal static partial nint libimobiledevice_version();

    [LibraryImport(Name)]
    internal static partial nint idevice_strerror(IDeviceError err);

    /// <remarks>devices: idevice_info_t* array, free with idevice_device_list_extended_free.</remarks>
    [LibraryImport(Name)]
    internal static partial IDeviceError idevice_get_device_list_extended(out nint devices, out int count);

    [LibraryImport(Name)]
    internal static partial IDeviceError idevice_device_list_extended_free(nint devices);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IDeviceError idevice_new_with_options(out IDeviceSafeHandle device, string? udid, DeviceLookup options);

    [LibraryImport(Name)]
    internal static partial IDeviceError idevice_free(nint device);

    [LibraryImport(Name)]
    internal static partial IDeviceError idevice_events_subscribe(
        out nint context,
        delegate* unmanaged<IDeviceEvent*, nint, void> callback,
        nint userData);

    [LibraryImport(Name)]
    internal static partial IDeviceError idevice_events_unsubscribe(nint context);

    // --- lockdown.h ---

    [LibraryImport(Name)]
    internal static partial nint lockdownd_strerror(LockdownError err);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial LockdownError lockdownd_client_new(IDeviceSafeHandle device, out nint client, string label);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial LockdownError lockdownd_client_new_with_handshake(IDeviceSafeHandle device, out nint client, string label);

    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_client_free(nint client);

    /// <summary>type: malloc'd string (same CRT as libplist, free with plist_mem_free).</summary>
    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_query_type(LockdownSafeHandle client, out nint type);

    /// <summary>Reboots the device into Recovery (iBoot). The device drops off usbmuxd right after.</summary>
    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_enter_recovery(LockdownSafeHandle client);

    // diagnostics_relay

    /// <summary>Starts com.apple.mobile.diagnostics_relay (lockdown handshake inside, needs pairing).</summary>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial DiagnosticsRelayError diagnostics_relay_client_start_service(IDeviceSafeHandle device, out nint client, string label);

    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_client_free(nint client);

    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_goodbye(nint client);

    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_restart(DiagnosticsRelaySafeHandle client, DiagnosticsRelayAction flags);

    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_shutdown(DiagnosticsRelaySafeHandle client, DiagnosticsRelayAction flags);

    /// <remarks>Either name or class may be null. result: owned plist (the "Diagnostics" dict).</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial DiagnosticsRelayError diagnostics_relay_query_ioregistry_entry(DiagnosticsRelaySafeHandle client, string? entryName, string? entryClass, out PlistSafeHandle result);

    /// <summary>pair_record NULL = use (or create) this machine's pair record, saved via usbmuxd.</summary>
    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_pair(LockdownSafeHandle client, nint pairRecord);

    /// <remarks>value: owned plist, freed by the SafeHandle.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial LockdownError lockdownd_get_value(LockdownSafeHandle client, string? domain, string? key, out PlistSafeHandle value);
}
