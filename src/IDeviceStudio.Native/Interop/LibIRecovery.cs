using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>
/// Raw bindings for libirecovery (include/libirecovery.h of the pinned commit). Keep enum values and
/// struct layouts in sync with that header.
/// </summary>
internal static unsafe partial class LibIRecovery
{
    internal const string Name = "libirecovery-1.0";

    /// <summary>
    /// Leading part of struct irecv_device_info. Only read through a pointer and never by value or
    /// in arrays: the trailing have_* bit fields are left out on purpose (their packing depends on
    /// the compiler's bit field rules), so the managed size is smaller than the native one.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct IRecvDeviceInfo
    {
        public uint Cpid;
        public uint Cprv;
        public uint Cpfm;
        public uint Scep;
        public uint Bdid;
        public ulong Ecid;
        public uint Ibfl;
        public nint Srnm;
        public nint Imei;
        public nint Srtg;
        public nint SerialString;
        public nint ApNonce;
        public uint ApNonceSize;
        public nint SepNonce;
        public uint SepNonceSize;
        public ushort Pid;
    }

    /// <summary>struct irecv_device (entry of the built-in device table).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct IRecvDevice
    {
        public nint ProductType;
        public nint HardwareModel;
        public uint BoardId;
        public uint ChipId;
        public nint DisplayName;
    }

    /// <summary>irecv_device_event_t.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct IRecvDeviceEvent
    {
        public IRecvDeviceEventType Type;
        public int Mode;
        public IRecvDeviceInfo* DeviceInfo;
    }

    internal enum IRecvDeviceEventType
    {
        Add = 1,
        Remove = 2,
    }

    [LibraryImport(Name)]
    internal static partial nint irecv_strerror(RecoveryError error);

    [LibraryImport(Name)]
    internal static partial nint irecv_version();

    /// <summary>On Windows a background thread polls SetupAPI every 500 ms. Present devices are reported as added.</summary>
    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_device_event_subscribe(out nint context, delegate* unmanaged<IRecvDeviceEvent*, nint, void> callback, nint userData);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_device_event_unsubscribe(nint context);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_open_with_ecid_and_attempts(out nint client, ulong ecid, int attempts);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_close(nint client);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_get_mode(RecoverySafeHandle client, out int mode);

    /// <remarks>Owned by the client; valid until it is closed.</remarks>
    [LibraryImport(Name)]
    internal static partial IRecvDeviceInfo* irecv_get_device_info(RecoverySafeHandle client);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RecoveryError irecv_setenv(RecoverySafeHandle client, string variable, string value);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_saveenv(RecoverySafeHandle client);

    [LibraryImport(Name)]
    internal static partial RecoveryError irecv_reboot(RecoverySafeHandle client);

    /// <summary>Static table, terminated by an entry with product_type == NULL.</summary>
    [LibraryImport(Name)]
    internal static partial IRecvDevice* irecv_devices_get_all();
}
