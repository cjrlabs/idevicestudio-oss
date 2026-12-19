using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Backup.Browse;

/// <summary>
/// The "file" column of Manifest.db: an NSKeyedArchiver plist of MBFile. Values are either inline or UIDs into
/// $objects; NSData appears as data or as a dict with NS.data.
/// </summary>
internal sealed class KeyedArchive
{
    private readonly IReadOnlyList<PlistValue> _objects;

    private KeyedArchive(IReadOnlyList<PlistValue> objects, PlistDict root)
    {
        _objects = objects;
        Root = root;
    }

    public PlistDict Root { get; }

    public static KeyedArchive? Parse(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || PlistParser.Parse(data) is not PlistDict archive
            || archive["$objects"] is not PlistArray objects
            || archive["$top"] is not PlistDict top
            || top["root"] is not PlistUid rootId
            || rootId.Value >= (ulong)objects.Items.Count
            || objects.Items[(int)rootId.Value] is not PlistDict root)
        {
            return null;
        }

        return new KeyedArchive(objects.Items, root);
    }

    public PlistValue? Resolve(PlistValue? value)
        => value is PlistUid uid && uid.Value < (ulong)_objects.Count ? _objects[(int)uid.Value] : value;

    public long? GetInt64(string key) => Resolve(Root[key]) switch
    {
        PlistInteger i when i.Value >= long.MinValue && i.Value <= long.MaxValue => (long)i.Value,
        _ => null,
    };

    public byte[]? GetData(string key) => Resolve(Root[key]) switch
    {
        PlistData data => data.Value.ToArray(),
        PlistDict dict when Resolve(dict["NS.data"]) is PlistData inner => inner.Value.ToArray(),
        _ => null,
    };
}
