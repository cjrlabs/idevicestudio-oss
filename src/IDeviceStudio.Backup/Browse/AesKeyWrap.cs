using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IDeviceStudio.Backup.Browse;

/// <summary>RFC 3394 AES key wrap, used by the backup keybag and per-file keys. Not in .NET, so built on AES-ECB.</summary>
internal static class AesKeyWrap
{
    private const ulong DefaultIv = 0xA6A6A6A6A6A6A6A6;

    /// <returns>The key, or null when the integrity check fails (wrong key-encryption key, i.e. wrong password).</returns>
    public static byte[]? Unwrap(ReadOnlySpan<byte> kek, ReadOnlySpan<byte> wrapped)
    {
        if (wrapped.Length < 24 || wrapped.Length % 8 != 0)
        {
            return null;
        }

        var n = (wrapped.Length / 8) - 1;
        var a = BinaryPrimitives.ReadUInt64BigEndian(wrapped);
        var r = new ulong[n];
        for (var i = 0; i < n; i++)
        {
            r[i] = BinaryPrimitives.ReadUInt64BigEndian(wrapped[(8 * (i + 1))..]);
        }

        using var aes = Aes.Create();
        aes.Key = kek.ToArray();
        Span<byte> block = stackalloc byte[16];
        Span<byte> output = stackalloc byte[16];
        for (var j = 5; j >= 0; j--)
        {
            for (var i = n; i >= 1; i--)
            {
                var t = (ulong)((n * j) + i);
                BinaryPrimitives.WriteUInt64BigEndian(block, a ^ t);
                BinaryPrimitives.WriteUInt64BigEndian(block[8..], r[i - 1]);
                aes.DecryptEcb(block, output, PaddingMode.None);
                a = BinaryPrimitives.ReadUInt64BigEndian(output);
                r[i - 1] = BinaryPrimitives.ReadUInt64BigEndian(output[8..]);
            }
        }

        if (a != DefaultIv)
        {
            return null;
        }

        var key = new byte[n * 8];
        for (var i = 0; i < n; i++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(8 * i), r[i]);
        }

        return key;
    }

    /// <summary>The inverse; only used by tests to build fixtures.</summary>
    public static byte[] Wrap(ReadOnlySpan<byte> kek, ReadOnlySpan<byte> key)
    {
        var n = key.Length / 8;
        var a = DefaultIv;
        var r = new ulong[n];
        for (var i = 0; i < n; i++)
        {
            r[i] = BinaryPrimitives.ReadUInt64BigEndian(key[(8 * i)..]);
        }

        using var aes = Aes.Create();
        aes.Key = kek.ToArray();
        Span<byte> block = stackalloc byte[16];
        Span<byte> output = stackalloc byte[16];
        for (var j = 0; j <= 5; j++)
        {
            for (var i = 1; i <= n; i++)
            {
                BinaryPrimitives.WriteUInt64BigEndian(block, a);
                BinaryPrimitives.WriteUInt64BigEndian(block[8..], r[i - 1]);
                aes.EncryptEcb(block, output, PaddingMode.None);
                a = BinaryPrimitives.ReadUInt64BigEndian(output) ^ (ulong)((n * j) + i);
                r[i - 1] = BinaryPrimitives.ReadUInt64BigEndian(output[8..]);
            }
        }

        var wrapped = new byte[(n + 1) * 8];
        BinaryPrimitives.WriteUInt64BigEndian(wrapped, a);
        for (var i = 0; i < n; i++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(wrapped.AsSpan(8 * (i + 1)), r[i]);
        }

        return wrapped;
    }
}
