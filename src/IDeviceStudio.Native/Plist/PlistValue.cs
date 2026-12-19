namespace IDeviceStudio.Native.Plist;

/// <summary>
/// Managed copy of a libplist node. Native nodes are converted right away and freed, so no
/// native memory escapes the Native layer.
/// </summary>
public abstract record PlistValue;

public sealed record PlistBoolean(bool Value) : PlistValue;

/// <summary>PLIST_INT covers both signed and unsigned 64-bit values, hence Int128.</summary>
public sealed record PlistInteger(Int128 Value) : PlistValue;

public sealed record PlistReal(double Value) : PlistValue;

public sealed record PlistString(string Value) : PlistValue;

public sealed record PlistDate(DateTimeOffset Value) : PlistValue;

public sealed record PlistData(ReadOnlyMemory<byte> Value) : PlistValue;

public sealed record PlistUid(ulong Value) : PlistValue;

public sealed record PlistNull : PlistValue
{
    public static PlistNull Instance { get; } = new();
}

public sealed record PlistArray(IReadOnlyList<PlistValue> Items) : PlistValue;

/// <summary>Keys keep the order delivered by the device.</summary>
public sealed record PlistDict(OrderedDictionary<string, PlistValue> Items) : PlistValue
{
    public PlistValue? this[string key] => Items.GetValueOrDefault(key);

    public string? GetString(string key) => (this[key] as PlistString)?.Value;

    public bool? GetBoolean(string key) => (this[key] as PlistBoolean)?.Value;

    public long? GetInt64(string key)
        => this[key] is PlistInteger i && i.Value >= long.MinValue && i.Value <= long.MaxValue ? (long)i.Value : null;
}
