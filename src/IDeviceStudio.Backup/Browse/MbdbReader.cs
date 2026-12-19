using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IDeviceStudio.Core.Backup;

namespace IDeviceStudio.Backup.Browse;

/// <summary>
/// Manifest.mbdb: the file list of backups made by iOS 9 and older (iOS 10 switched to Manifest.db).
/// Header "mbdb\x05\x00", then one record per file: domain, path, link target, data hash, encryption key
/// (big-endian u16 length, 0xFFFF = none), mode, inode, uid, gid, mtime, atime, ctime, size,
/// protection class, property count and properties. The stored file is named SHA1(domain + "-" + path).
/// </summary>
internal static class MbdbReader
{
    private static ReadOnlySpan<byte> Magic => "mbdb\x05\x00"u8;

    internal readonly record struct Record(BackupEntry Entry, byte[]? EncryptionKey, int ProtectionClass);

    public static List<Record> Read(ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        if (!data.StartsWith(Magic))
        {
            throw new InvalidDataException("Not a Manifest.mbdb file.");
        }

        var records = new List<Record>();
        var position = Magic.Length;
        while (position < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var domain = ReadString(data, ref position) ?? string.Empty;
            var path = ReadString(data, ref position) ?? string.Empty;
            _ = ReadBytes(data, ref position); // link target
            _ = ReadBytes(data, ref position); // data hash
            var key = ReadBytes(data, ref position);
            var mode = ReadUInt16(data, ref position);
            position += 8 + 4 + 4; // inode, uid, gid
            var modified = ReadUInt32(data, ref position);
            position += 4 + 4; // atime, ctime
            var size = (long)ReadUInt64(data, ref position);
            var protection = data[Require(data, position, 1)];
            position++;
            var properties = data[Require(data, position, 1)];
            position++;
            for (var i = 0; i < properties; i++)
            {
                _ = ReadBytes(data, ref position);
                _ = ReadBytes(data, ref position);
            }

            var kind = (mode & 0xF000) switch
            {
                0x4000 => BackupEntryKind.Directory,
                0xA000 => BackupEntryKind.Symlink,
                _ => BackupEntryKind.File,
            };
            var entry = new BackupEntry(
                FileId(domain, path),
                domain,
                path,
                kind,
                kind == BackupEntryKind.File ? size : 0,
                modified > 0 ? DateTimeOffset.FromUnixTimeSeconds(modified) : null);
            records.Add(new Record(entry, key, protection));
        }

        return records;
    }

#pragma warning disable CA5350 // Not security: the backup format names stored files by this SHA-1.
    internal static string FileId(string domain, string path)
        => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(domain + "-" + path)));
#pragma warning restore CA5350

    private static string? ReadString(ReadOnlySpan<byte> data, ref int position)
        => ReadBytes(data, ref position) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private static byte[]? ReadBytes(ReadOnlySpan<byte> data, ref int position)
    {
        var length = ReadUInt16(data, ref position);
        if (length == 0xFFFF)
        {
            return null;
        }

        var bytes = data.Slice(Require(data, position, length), length).ToArray();
        position += length;
        return bytes;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, ref int position)
    {
        var value = BinaryPrimitives.ReadUInt16BigEndian(data[Require(data, position, 2)..]);
        position += 2;
        return value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, ref int position)
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(data[Require(data, position, 4)..]);
        position += 4;
        return value;
    }

    private static ulong ReadUInt64(ReadOnlySpan<byte> data, ref int position)
    {
        var value = BinaryPrimitives.ReadUInt64BigEndian(data[Require(data, position, 8)..]);
        position += 8;
        return value;
    }

    private static int Require(ReadOnlySpan<byte> data, int position, int count)
        => position >= 0 && count >= 0 && position + count <= data.Length
            ? position
            : throw new InvalidDataException("Manifest.mbdb is truncated.");
}
