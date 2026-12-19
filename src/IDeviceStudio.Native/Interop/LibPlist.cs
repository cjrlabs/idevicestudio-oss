using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>Raw bindings for libplist (include/plist/plist.h of the pinned commit).</summary>
internal static partial class LibPlist
{
    internal const string Name = "libplist-2.0";

    /// <summary>plist_type. PLIST_UINT is an alias of PLIST_INT.</summary>
    internal enum PlistType
    {
        None = -1,
        Boolean = 0,
        Int = 1,
        Real = 2,
        String = 3,
        Array = 4,
        Dict = 5,
        Date = 6,
        Data = 7,
        Key = 8,
        Uid = 9,
        Null = 10,
    }

    [LibraryImport(Name)]
    internal static partial void plist_free(nint plist);

    [LibraryImport(Name)]
    internal static partial nint plist_new_array();

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint plist_new_string(string value);

    /// <remarks>The array takes ownership of <paramref name="item"/>.</remarks>
    [LibraryImport(Name)]
    internal static partial void plist_array_append_item(nint array, nint item);

    /// <summary>Frees memory returned by libplist (strings, dict keys). Uses libplist's own CRT.</summary>
    [LibraryImport(Name)]
    internal static partial void plist_mem_free(nint ptr);

    [LibraryImport(Name)]
    internal static partial PlistType plist_get_node_type(nint node);

    [LibraryImport(Name)]
    internal static partial void plist_get_bool_val(nint node, out byte val);

    [LibraryImport(Name)]
    internal static partial void plist_get_uint_val(nint node, out ulong val);

    [LibraryImport(Name)]
    internal static partial void plist_get_int_val(nint node, out long val);

    [LibraryImport(Name)]
    internal static partial int plist_int_val_is_negative(nint node);

    [LibraryImport(Name)]
    internal static partial void plist_get_real_val(nint node, out double val);

    [LibraryImport(Name)]
    internal static partial void plist_get_uid_val(nint node, out ulong val);

    [LibraryImport(Name)]
    internal static partial void plist_get_unix_date_val(nint node, out long sec);

    /// <summary>Pointer into the node's buffer; must not be freed.</summary>
    [LibraryImport(Name)]
    internal static partial nint plist_get_string_ptr(nint node, out ulong length);

    /// <summary>Pointer into the node's buffer; must not be freed.</summary>
    [LibraryImport(Name)]
    internal static partial nint plist_get_data_ptr(nint node, out ulong length);

    [LibraryImport(Name)]
    internal static partial uint plist_array_get_size(nint node);

    /// <summary>Borrowed child node; must not be freed.</summary>
    [LibraryImport(Name)]
    internal static partial nint plist_array_get_item(nint node, uint n);

    [LibraryImport(Name)]
    internal static partial void plist_dict_new_iter(nint node, out nint iter);

    /// <summary>key must be freed with plist_mem_free; val is borrowed and NULL at the end.</summary>
    [LibraryImport(Name)]
    internal static partial void plist_dict_next_item(nint node, nint iter, out nint key, out nint val);

    [LibraryImport(Name)]
    internal static partial void plist_dict_free_iter(nint iter);

    /// <summary>plist_err_t (subset).</summary>
    internal enum PlistError
    {
        Success = 0,
        InvalidArg = -1,
        Format = -2,
        Parse = -3,
        NoMem = -4,
        Io = -5,
        CircularRef = -6,
        MaxNesting = -7,
        Unknown = -255,
    }

    /// <summary>Parses XML, binary, JSON or OpenStep plists. format may be NULL.</summary>
    [LibraryImport(Name)]
    internal static unsafe partial PlistError plist_from_memory(byte* data, uint length, out PlistSafeHandle plist, nint format);

    // --- Building (TSS requests) ---

    [LibraryImport(Name)]
    internal static partial nint plist_new_dict();

    [LibraryImport(Name)]
    internal static partial nint plist_new_bool(byte value);

    [LibraryImport(Name)]
    internal static partial nint plist_new_uint(ulong value);

    [LibraryImport(Name)]
    internal static unsafe partial nint plist_new_data(byte* value, ulong length);

    /// <summary>Takes ownership of <paramref name="item"/>.</summary>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial PlistError plist_dict_set_item(nint node, string key, nint item);

    /// <summary>Borrowed node (owned by the dict), or 0.</summary>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint plist_dict_get_item(nint node, string key);

    /// <summary>xml: free with plist_mem_free.</summary>
    [LibraryImport(Name)]
    internal static partial PlistError plist_to_xml(nint plist, out nint xml, out uint length);

    /// <summary>Static string.</summary>
    [LibraryImport(Name)]
    internal static partial nint libplist_version();
}
