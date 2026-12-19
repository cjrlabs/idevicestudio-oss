using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;
using static IDeviceStudio.Native.Interop.LibPlist;

namespace IDeviceStudio.Native.Plist;

/// <summary>Converts a native plist tree into <see cref="PlistValue"/>.</summary>
internal static class PlistReader
{
    // Device plists are shallow; the limit only guards against malformed or hostile input.
    private const int MaxDepth = 64;

    internal static PlistValue Read(PlistSafeHandle handle)
    {
        var added = false;
        handle.DangerousAddRef(ref added);
        try
        {
            return Read(handle.DangerousGetHandle(), 0);
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    private static unsafe PlistValue Read(nint node, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException($"Plist nesting exceeds {MaxDepth} levels.");
        }

        switch (plist_get_node_type(node))
        {
            case PlistType.Boolean:
                plist_get_bool_val(node, out var b);
                return new PlistBoolean(b != 0);

            case PlistType.Int:
                if (plist_int_val_is_negative(node) != 0)
                {
                    plist_get_int_val(node, out var s);
                    return new PlistInteger(s);
                }

                plist_get_uint_val(node, out var u);
                return new PlistInteger(u);

            case PlistType.Real:
                plist_get_real_val(node, out var r);
                return new PlistReal(r);

            case PlistType.String:
            case PlistType.Key:
                return new PlistString(ReadUtf8(plist_get_string_ptr(node, out var len), len));

            case PlistType.Date:
                plist_get_unix_date_val(node, out var sec);
                return new PlistDate(DateTimeOffset.FromUnixTimeSeconds(sec));

            case PlistType.Data:
            {
                var ptr = plist_get_data_ptr(node, out var length);
                return new PlistData(ptr == 0 || length == 0
                    ? ReadOnlyMemory<byte>.Empty
                    : new ReadOnlySpan<byte>((void*)ptr, checked((int)length)).ToArray());
            }

            case PlistType.Uid:
                plist_get_uid_val(node, out var uid);
                return new PlistUid(uid);

            case PlistType.Array:
            {
                var size = plist_array_get_size(node);
                var items = new List<PlistValue>((int)Math.Min(size, 4096));
                for (uint i = 0; i < size; i++)
                {
                    items.Add(Read(plist_array_get_item(node, i), depth + 1));
                }

                return new PlistArray(items);
            }

            case PlistType.Dict:
                return ReadDictionary(node, depth);

            case PlistType.Null:
                return PlistNull.Instance;

            default:
                throw new InvalidDataException("Unknown plist node type.");
        }
    }

    private static PlistDict ReadDictionary(nint node, int depth)
    {
        var items = new OrderedDictionary<string, PlistValue>(StringComparer.Ordinal);
        plist_dict_new_iter(node, out var iter);
        try
        {
            while (true)
            {
                plist_dict_next_item(node, iter, out var keyPtr, out var value);
                if (value == 0)
                {
                    plist_mem_free(keyPtr);
                    break;
                }

                string key;
                try
                {
                    key = Marshal.PtrToStringUTF8(keyPtr) ?? string.Empty;
                }
                finally
                {
                    plist_mem_free(keyPtr);
                }

                items[key] = Read(value, depth + 1);
            }
        }
        finally
        {
            plist_dict_free_iter(iter);
        }

        return new PlistDict(items);
    }

    private static unsafe string ReadUtf8(nint ptr, ulong length)
        => ptr == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString((byte*)ptr, checked((int)length));
}

/// <summary>Parses serialized plists (XML, binary, JSON, OpenStep) via libplist.</summary>
public static class PlistParser
{
    /// <exception cref="InvalidDataException">The data is not a valid plist.</exception>
    public static unsafe PlistValue Parse(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            throw new InvalidDataException("Empty plist.");
        }

        fixed (byte* ptr = data)
        {
            var error = LibPlist.plist_from_memory(ptr, checked((uint)data.Length), out var handle, 0);
            using (handle)
            {
                if (error != LibPlist.PlistError.Success || handle.IsInvalid)
                {
                    throw new InvalidDataException($"Invalid plist ({error}).");
                }

                return PlistReader.Read(handle);
            }
        }
    }
}
