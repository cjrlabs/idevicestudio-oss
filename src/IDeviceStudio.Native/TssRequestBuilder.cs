using System.Globalization;
using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;
using static IDeviceStudio.Native.Interop.LibPlist;

namespace IDeviceStudio.Native;

/// <summary>
/// Device values for a TSS request. For a pure "is this build signed?" check the ECID and nonces do
/// not have to be the real ones (Apple answers per build, not per device), so callers pass random
/// values and no device data leaves the computer.
/// </summary>
public sealed record TssDevice(uint ChipId, uint BoardId, ulong Ecid, byte[] ApNonce, byte[] SepNonce);

/// <summary>Building a TSS request failed (no matching build identity, malformed manifest, libtatsu error).</summary>
public sealed class TssException(string message) : Exception(message);

/// <summary>Builds the AP part of a TSS request with libtatsu (like idevicerestore and tsschecker do).</summary>
public static unsafe class TssRequestBuilder
{
    /// <summary>
    /// Returns the request as plist XML, ready to POST to Apple's TSS server.
    /// </summary>
    /// <param name="buildManifest">BuildManifest.plist from the IPSW (XML or binary).</param>
    /// <param name="device">Chip and board select the build identity (the "Erase" one).</param>
    /// <param name="img4">True for A7 and newer; img3 for older 32-bit devices.</param>
    public static byte[] BuildApRequest(ReadOnlySpan<byte> buildManifest, TssDevice device, bool img4)
    {
        ArgumentNullException.ThrowIfNull(device);
        PlistSafeHandle manifest;
        fixed (byte* data = buildManifest)
        {
            var error = plist_from_memory(data, checked((uint)buildManifest.Length), out manifest, 0);
            if (error != PlistError.Success || manifest.IsInvalid)
            {
                manifest.Dispose();
                throw new TssException($"BuildManifest could not be parsed ({error}).");
            }
        }

        nint parameters = 0;
        nint request = 0;
        var added = false;
        manifest.DangerousAddRef(ref added);
        try
        {
            var identity = FindIdentity(manifest.DangerousGetHandle(), device.ChipId, device.BoardId)
                ?? throw new TssException($"No build identity for chip 0x{device.ChipId:X} board 0x{device.BoardId:X}.");

            parameters = plist_new_dict();
            Set(parameters, "ApECID", plist_new_uint(device.Ecid));
            Set(parameters, "ApNonce", NewData(device.ApNonce));
            Set(parameters, "ApSepNonce", NewData(device.SepNonce));
            Set(parameters, "ApProductionMode", plist_new_bool(1));
            Set(parameters, "ApSecurityMode", plist_new_bool(1));
            Set(parameters, "ApSupportsImg4", plist_new_bool(img4 ? (byte)1 : (byte)0));
            Check(LibTatsu.tss_parameters_add_from_manifest(parameters, identity, true), "tss_parameters_add_from_manifest");

            request = LibTatsu.tss_request_new(0);
            if (request == 0)
            {
                throw new TssException("tss_request_new failed.");
            }

            Check(LibTatsu.tss_request_add_common_tags(request, parameters, 0), "tss_request_add_common_tags");
            Check(LibTatsu.tss_request_add_ap_tags(request, parameters, 0), "tss_request_add_ap_tags");
            Check(
                img4 ? LibTatsu.tss_request_add_ap_img4_tags(request, parameters) : LibTatsu.tss_request_add_ap_img3_tags(request, parameters),
                img4 ? "tss_request_add_ap_img4_tags" : "tss_request_add_ap_img3_tags");

            if (plist_to_xml(request, out var xml, out var length) != PlistError.Success || xml == 0)
            {
                throw new TssException("plist_to_xml failed.");
            }

            try
            {
                return new ReadOnlySpan<byte>((void*)xml, checked((int)length)).ToArray();
            }
            finally
            {
                plist_mem_free(xml);
            }
        }
        finally
        {
            if (request != 0)
            {
                plist_free(request);
            }

            if (parameters != 0)
            {
                plist_free(parameters);
            }

            if (added)
            {
                manifest.DangerousRelease();
            }

            manifest.Dispose();
        }
    }

    /// <summary>The identity for this chip/board, preferring RestoreBehavior "Erase" over "Update". Borrowed node.</summary>
    private static nint? FindIdentity(nint manifest, uint chipId, uint boardId)
    {
        var identities = plist_dict_get_item(manifest, "BuildIdentities");
        if (identities == 0 || plist_get_node_type(identities) != PlistType.Array)
        {
            return null;
        }

        nint? fallback = null;
        var count = plist_array_get_size(identities);
        for (uint i = 0; i < count; i++)
        {
            var identity = plist_array_get_item(identities, i);
            if (ReadHex(identity, "ApChipID") != chipId || ReadHex(identity, "ApBoardID") != boardId)
            {
                continue;
            }

            var info = plist_dict_get_item(identity, "Info");
            if (info != 0 && ReadString(info, "RestoreBehavior") == "Erase")
            {
                return identity;
            }

            fallback ??= identity;
        }

        return fallback;
    }

    /// <summary>ApChipID / ApBoardID are strings like "0x8015" in the manifest.</summary>
    private static uint? ReadHex(nint dict, string key)
    {
        var text = ReadString(dict, key);
        return text is not null && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string? ReadString(nint dict, string key)
    {
        var node = plist_dict_get_item(dict, key);
        if (node == 0 || plist_get_node_type(node) != PlistType.String)
        {
            return null;
        }

        var ptr = plist_get_string_ptr(node, out var length);
        return ptr == 0 ? null : Marshal.PtrToStringUTF8(ptr, checked((int)length));
    }

    private static nint NewData(byte[] value)
    {
        fixed (byte* data = value)
        {
            return plist_new_data(data, (ulong)value.Length);
        }
    }

    private static void Set(nint dict, string key, nint item)
    {
        if (plist_dict_set_item(dict, key, item) != PlistError.Success)
        {
            plist_free(item);
            throw new TssException($"plist_dict_set_item({key}) failed.");
        }
    }

    private static void Check(int result, string operation)
    {
        if (result != 0)
        {
            throw new TssException($"{operation} failed ({result}).");
        }
    }
}
