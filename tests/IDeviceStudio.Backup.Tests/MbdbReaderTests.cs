using System.Buffers.Binary;
using System.Text;
using IDeviceStudio.Backup.Browse;
using IDeviceStudio.Core.Backup;

namespace IDeviceStudio.Backup.Tests;

public sealed class MbdbReaderTests
{
    [Fact]
    public void ReadsRecordsAndComputesFileIds()
    {
        using var data = new MemoryStream();
        data.Write("mbdb\x05\x00"u8);
        WriteRecord(data, "HomeDomain", "Library/AddressBook", 0x41ED, 0, key: null, properties: 0);
        WriteRecord(data, "HomeDomain", "Library/AddressBook/AddressBook.sqlitedb", 0x81A4, 12345, key: [1, 2, 3, 4, 5], properties: 1);

        var records = MbdbReader.Read(data.ToArray(), TestContext.Current.CancellationToken);

        Assert.Equal(2, records.Count);
        Assert.Equal(BackupEntryKind.Directory, records[0].Entry.Kind);
        var file = records[1];
        Assert.Equal(BackupEntryKind.File, file.Entry.Kind);
        Assert.Equal(12345, file.Entry.Size);
        Assert.Equal("Library/AddressBook/AddressBook.sqlitedb", file.Entry.RelativePath);
        // Known ID of the iOS address book in every backup.
        Assert.Equal("31bb7ba8914766d4ba40d6dfb6113c8b614be442", file.Entry.FileId);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, file.EncryptionKey);
        Assert.Equal(3, file.ProtectionClass);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_400_000_000), file.Entry.Modified);
    }

    [Fact]
    public void RejectsOtherFiles()
        => Assert.Throws<InvalidDataException>(() => MbdbReader.Read("SQLite format 3\0"u8, TestContext.Current.CancellationToken));

    [Fact]
    public void RejectsTruncatedRecord()
    {
        using var data = new MemoryStream();
        data.Write("mbdb\x05\x00"u8);
        WriteRecord(data, "HomeDomain", "a", 0x81A4, 1, key: null, properties: 0);
        var bytes = data.ToArray()[..^5];
        Assert.Throws<InvalidDataException>(() => MbdbReader.Read(bytes, TestContext.Current.CancellationToken));
    }

    private static void WriteRecord(MemoryStream data, string domain, string path, ushort mode, long size, byte[]? key, int properties)
    {
        WriteString(data, Encoding.UTF8.GetBytes(domain));
        WriteString(data, Encoding.UTF8.GetBytes(path));
        WriteString(data, null);
        WriteString(data, null);
        WriteString(data, key);
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, mode);
        data.Write(buffer[..2]);
        data.Write(new byte[8 + 4 + 4]);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, 1_400_000_000);
        data.Write(buffer[..4]);
        data.Write(new byte[4 + 4]);
        BinaryPrimitives.WriteUInt64BigEndian(buffer, (ulong)size);
        data.Write(buffer);
        data.WriteByte(3);
        data.WriteByte((byte)properties);
        for (var i = 0; i < properties; i++)
        {
            WriteString(data, "name"u8.ToArray());
            WriteString(data, "value"u8.ToArray());
        }
    }

    private static void WriteString(MemoryStream data, byte[]? value)
    {
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, value is null ? (ushort)0xFFFF : (ushort)value.Length);
        data.Write(length);
        if (value is not null)
        {
            data.Write(value);
        }
    }
}
