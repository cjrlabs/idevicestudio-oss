using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native.Plist;

/// <summary>Managed plist → new native node (owned by the caller; free with plist_free or hand it to a container).</summary>
internal static class PlistWriter
{
    internal static unsafe nint Write(PlistValue value)
    {
        switch (value)
        {
            case PlistDict dict:
                var node = LibPlist.plist_new_dict();
                foreach (var (key, item) in dict.Items)
                {
                    _ = LibPlist.plist_dict_set_item(node, key, Write(item));
                }

                return node;
            case PlistArray array:
                var list = LibPlist.plist_new_array();
                foreach (var item in array.Items)
                {
                    LibPlist.plist_array_append_item(list, Write(item));
                }

                return list;
            case PlistString text:
                return LibPlist.plist_new_string(text.Value);
            case PlistBoolean flag:
                return LibPlist.plist_new_bool(flag.Value ? (byte)1 : (byte)0);
            case PlistInteger number when number.Value >= 0 && number.Value <= ulong.MaxValue:
                return LibPlist.plist_new_uint((ulong)number.Value);
            case PlistData data:
                fixed (byte* p = data.Value.Span)
                {
                    return LibPlist.plist_new_data(p, (ulong)data.Value.Length);
                }

            default:
                throw new NotSupportedException($"Writing {value.GetType().Name} is not supported.");
        }
    }
}
