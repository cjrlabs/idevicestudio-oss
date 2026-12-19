using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>
/// Raw bindings for libtatsu (include/libtatsu/tss.h of the pinned commit). Only request building is
/// used; sending happens in managed code so status codes and cancellation are under our control.
/// All functions return 0 on success.
/// </summary>
internal static partial class LibTatsu
{
    internal const string Name = "libtatsu";

    /// <summary>Copies the identity's UniqueBuildID, ApChipID, ApBoardID, ... and (optionally) its Manifest into parameters.</summary>
    [LibraryImport(Name)]
    internal static partial int tss_parameters_add_from_manifest(nint parameters, nint buildIdentity, [MarshalAs(UnmanagedType.U1)] bool includeManifest);

    /// <summary>overrides may be 0. Returns an owned dict.</summary>
    [LibraryImport(Name)]
    internal static partial nint tss_request_new(nint overrides);

    [LibraryImport(Name)]
    internal static partial int tss_request_add_common_tags(nint request, nint parameters, nint overrides);

    [LibraryImport(Name)]
    internal static partial int tss_request_add_ap_tags(nint request, nint parameters, nint overrides);

    [LibraryImport(Name)]
    internal static partial int tss_request_add_ap_img4_tags(nint request, nint parameters);

    [LibraryImport(Name)]
    internal static partial int tss_request_add_ap_img3_tags(nint request, nint parameters);
}
