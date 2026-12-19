using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace IDeviceStudio.Backup.Browse;

/// <summary>
/// The BackupKeyBag from Manifest.plist: TLV records (4-byte tag, 4-byte big-endian length). The password
/// unlocks the class keys: PBKDF2-SHA256 (DPSL/DPIC, iOS 10.2+) then PBKDF2-SHA1 (SALT/ITER), then RFC 3394
/// unwrap of each class key (WPKY) whose WRAP flag includes the passcode bit.
/// </summary>
internal sealed class BackupKeybag
{
    private const int WrapPasscode = 2;

    private readonly Dictionary<string, byte[]> _attributes = new(StringComparer.Ordinal);
    private readonly List<ClassKey> _classes = [];

    private BackupKeybag()
    {
    }

    private sealed class ClassKey
    {
        public int Class { get; set; }

        public int Wrap { get; set; }

        public byte[]? WrappedKey { get; set; }
    }

    /// <exception cref="InvalidDataException">Malformed keybag.</exception>
    public static BackupKeybag Parse(ReadOnlySpan<byte> data)
    {
        var bag = new BackupKeybag();
        ClassKey? current = null;
        var offset = 0;
        while (offset + 8 <= data.Length)
        {
            var tag = Encoding.ASCII.GetString(data.Slice(offset, 4));
            var length = BinaryPrimitives.ReadInt32BigEndian(data[(offset + 4)..]);
            if (length < 0 || offset + 8 + length > data.Length)
            {
                throw new InvalidDataException("Keybag record out of range.");
            }

            var value = data.Slice(offset + 8, length);
            offset += 8 + length;

            // A UUID after the header starts a class key record.
            if (tag == "UUID" && bag._attributes.ContainsKey("UUID"))
            {
                current = new ClassKey();
                bag._classes.Add(current);
                continue;
            }

            if (current is null)
            {
                bag._attributes[tag] = value.ToArray();
                continue;
            }

            switch (tag)
            {
                case "CLAS":
                    current.Class = ReadInt(value);
                    break;
                case "WRAP":
                    current.Wrap = ReadInt(value);
                    break;
                case "WPKY":
                    current.WrappedKey = value.ToArray();
                    break;
            }
        }

        return bag;
    }

    /// <returns>Protection class → key; null when the password is wrong.</returns>
    public Dictionary<int, byte[]>? Unlock(string password)
    {
        var passcodeKey = DerivePasscodeKey(Encoding.UTF8.GetBytes(password));
        var keys = new Dictionary<int, byte[]>();
        foreach (var entry in _classes)
        {
            if (entry.WrappedKey is null || (entry.Wrap & WrapPasscode) == 0)
            {
                continue;
            }

            var key = AesKeyWrap.Unwrap(passcodeKey, entry.WrappedKey);
            if (key is null)
            {
                return null;
            }

            keys[entry.Class] = key;
        }

        return keys.Count > 0 ? keys : null;
    }

    internal byte[] DerivePasscodeKey(byte[] password)
    {
        var salt = _attributes.GetValueOrDefault("SALT") ?? throw new InvalidDataException("Keybag without SALT.");
        var iterations = _attributes.TryGetValue("ITER", out var iter) ? ReadInt(iter) : throw new InvalidDataException("Keybag without ITER.");
        var input = password;
        if (_attributes.TryGetValue("DPSL", out var dpsl) && _attributes.TryGetValue("DPIC", out var dpic))
        {
            input = Rfc2898DeriveBytes.Pbkdf2(password, dpsl, ReadInt(dpic), HashAlgorithmName.SHA256, 32);
        }

        return Rfc2898DeriveBytes.Pbkdf2(input, salt, iterations, HashAlgorithmName.SHA1, 32);
    }

    private static int ReadInt(ReadOnlySpan<byte> value) => value.Length switch
    {
        4 => BinaryPrimitives.ReadInt32BigEndian(value),
        8 => checked((int)BinaryPrimitives.ReadInt64BigEndian(value)),
        _ => throw new InvalidDataException("Keybag integer of unexpected size."),
    };
}
