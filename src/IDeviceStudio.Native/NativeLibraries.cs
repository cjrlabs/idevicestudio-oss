using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

// Load our native libs only from the app directory (no PATH / CWD probing → no DLL planting).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]

namespace IDeviceStudio.Native;

/// <summary>Native library version info and debug switch.</summary>
public static class NativeLibraries
{
    public static string LibPlistVersion => Marshal.PtrToStringUTF8(LibPlist.libplist_version()) ?? "?";

    public static string LibIMobileDeviceVersion => Marshal.PtrToStringUTF8(LibIMobileDevice.libimobiledevice_version()) ?? "?";

    public static string LibIRecoveryVersion => Marshal.PtrToStringUTF8(LibIRecovery.irecv_version()) ?? "?";

    /// <summary>Enables libimobiledevice debug output on stderr.</summary>
    public static void SetDebugOutput(bool enabled) => LibIMobileDevice.idevice_set_debug_level(enabled ? 1 : 0);
}
