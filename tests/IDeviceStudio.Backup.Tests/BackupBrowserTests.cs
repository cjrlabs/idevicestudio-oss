using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IDeviceStudio.Backup.Browse;
using IDeviceStudio.Core.Backup;
using Microsoft.Data.Sqlite;

namespace IDeviceStudio.Backup.Tests;

public sealed class BackupBrowserTests : IDisposable
{
    private const string Password = "test-password";
    private static readonly byte[] s_content = Encoding.UTF8.GetBytes("Hello from the backup, 37 bytes long!");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ids-backup-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Key_wrap_matches_rfc3394_vector()
    {
        var kek = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        var wrapped = Convert.FromHexString("1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5");
        Assert.Equal(wrapped, AesKeyWrap.Wrap(kek, key));
        Assert.Equal(key, AesKeyWrap.Unwrap(kek, wrapped));
        Assert.Null(AesKeyWrap.Unwrap(new byte[16], wrapped));
    }

    [Fact]
    public async Task Unencrypted_backup_lists_and_extracts()
    {
        var folder = CreateBackup(encrypted: false);
        var browser = new BackupBrowser(Path.Combine(_root, "tmp"));
        var summary = Assert.Single(await browser.ListAsync(_root, TestContext.Current.CancellationToken));
        Assert.Equal("Test iPhone", summary.DeviceName);
        Assert.False(summary.IsEncrypted);
        Assert.Equal(folder, summary.Path);

        var archive = await browser.OpenAsync(summary, null, TestContext.Current.CancellationToken);
        var file = Assert.Single(archive.Entries, e => e.Kind == BackupEntryKind.File);
        Assert.Equal("Media/DCIM/100APPLE/IMG_0001.TXT", file.RelativePath);
        Assert.Equal(s_content.Length, file.Size);
        Assert.Contains(archive.Entries, e => e.Kind == BackupEntryKind.Directory);

        using var output = new MemoryStream();
        await archive.ExtractAsync(file, output, TestContext.Current.CancellationToken);
        Assert.Equal(s_content, output.ToArray());
    }

    [Fact]
    public async Task Encrypted_backup_needs_the_right_password()
    {
        CreateBackup(encrypted: true);
        var browser = new BackupBrowser(Path.Combine(_root, "tmp"));
        var summary = Assert.Single(await browser.ListAsync(_root, TestContext.Current.CancellationToken));
        Assert.True(summary.IsEncrypted);

        await Assert.ThrowsAsync<BackupPasswordException>(() => browser.OpenAsync(summary, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<BackupPasswordException>(() => browser.OpenAsync(summary, "wrong", TestContext.Current.CancellationToken));

        var archive = await browser.OpenAsync(summary, Password, TestContext.Current.CancellationToken);
        var file = Assert.Single(archive.Entries, e => e.Kind == BackupEntryKind.File);
        using var output = new MemoryStream();
        await archive.ExtractAsync(file, output, TestContext.Current.CancellationToken);
        Assert.Equal(s_content, output.ToArray());

        // The decrypted Manifest.db does not stay on disk.
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "tmp")));
    }

    /// <summary>A minimal mobilebackup2 folder: one directory and one file in CameraRollDomain.</summary>
    private string CreateBackup(bool encrypted)
    {
        var folder = Path.Combine(_root, "00008020-0011223344556677");
        Directory.CreateDirectory(folder);
        const string domain = "CameraRollDomain";
        const string path = "Media/DCIM/100APPLE/IMG_0001.TXT";
#pragma warning disable CA5350 // the backup format uses SHA-1 file IDs
        var fileId = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(domain + "-" + path)));
#pragma warning restore CA5350

        byte[]? keybag = null;
        byte[]? manifestKey = null;
        byte[]? fileKeyBlob = null;
        byte[] stored = s_content;
        byte[]? manifestDbKey = null;
        if (encrypted)
        {
            // Keybag with one class key (class 3) wrapped by the password-derived key.
            var salt = RandomNumberGenerator.GetBytes(20);
            var dpsl = RandomNumberGenerator.GetBytes(20);
            var classKey = RandomNumberGenerator.GetBytes(32);
            keybag = Keybag(salt, 10, dpsl, 10, classKey: null);
            var passcodeKey = BackupKeybag.Parse(keybag).DerivePasscodeKey(Encoding.UTF8.GetBytes(Password));
            keybag = Keybag(salt, 10, dpsl, 10, AesKeyWrap.Wrap(passcodeKey, classKey));

            var fileKey = RandomNumberGenerator.GetBytes(32);
            fileKeyBlob = [.. ClassPrefix(3), .. AesKeyWrap.Wrap(classKey, fileKey)];
            stored = Encrypt(fileKey, s_content, pkcs7: true);
            manifestDbKey = RandomNumberGenerator.GetBytes(32);
            manifestKey = [.. ClassPrefix(3), .. AesKeyWrap.Wrap(classKey, manifestDbKey)];
        }

        Directory.CreateDirectory(Path.Combine(folder, fileId[..2]));
        File.WriteAllBytes(Path.Combine(folder, fileId[..2], fileId), stored);

        var db = Path.Combine(_root, "plain.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE Files (fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB)";
            create.ExecuteNonQuery();
            Insert(connection, "d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1d1", domain, "Media/DCIM", 2, MbFile(0, null, 0));
            Insert(connection, fileId, domain, path, 1, MbFile(s_content.Length, fileKeyBlob, 3));
        }

        var dbBytes = File.ReadAllBytes(db);
        File.Delete(db);
        File.WriteAllBytes(Path.Combine(folder, "Manifest.db"), manifestDbKey is null ? dbBytes : Encrypt(manifestDbKey, dbBytes, pkcs7: true));

        var manifest = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict>");
        manifest.Append(encrypted ? "<key>IsEncrypted</key><true/>" : "<key>IsEncrypted</key><false/>");
        manifest.Append("<key>Lockdown</key><dict><key>DeviceName</key><string>Test iPhone</string><key>ProductType</key><string>iPhone11,8</string><key>ProductVersion</key><string>18.7</string></dict>");
        if (keybag is not null)
        {
            manifest.Append("<key>BackupKeyBag</key><data>").Append(Convert.ToBase64String(keybag)).Append("</data>");
            manifest.Append("<key>ManifestKey</key><data>").Append(Convert.ToBase64String(manifestKey!)).Append("</data>");
        }

        manifest.Append("</dict></plist>");
        File.WriteAllText(Path.Combine(folder, "Manifest.plist"), manifest.ToString());
        File.WriteAllText(Path.Combine(folder, "Status.plist"), "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>SnapshotState</key><string>finished</string><key>Date</key><date>2026-12-09T12:00:00Z</date></dict></plist>");
        return folder;
    }

    private static void Insert(SqliteConnection connection, string id, string domain, string path, int flags, byte[] blob)
    {
        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO Files VALUES ($id, $domain, $path, $flags, $file)";
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$domain", domain);
        insert.Parameters.AddWithValue("$path", path);
        insert.Parameters.AddWithValue("$flags", flags);
        insert.Parameters.AddWithValue("$file", blob);
        insert.ExecuteNonQuery();
    }

    /// <summary>NSKeyedArchiver XML: root MBFile with Size, LastModified, ProtectionClass, EncryptionKey (UID → NS.data).</summary>
    private static byte[] MbFile(long size, byte[]? key, int protectionClass)
    {
        var keyRef = key is null ? string.Empty : "<key>EncryptionKey</key><dict><key>CF$UID</key><integer>2</integer></dict>";
        var keyObject = key is null ? "<string>$null</string>" : $"<dict><key>NS.data</key><data>{Convert.ToBase64String(key)}</data></dict>";
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict>"
            + "<key>$archiver</key><string>NSKeyedArchiver</string>"
            + "<key>$top</key><dict><key>root</key><dict><key>CF$UID</key><integer>1</integer></dict></dict>"
            + "<key>$objects</key><array><string>$null</string>"
            + $"<dict><key>Size</key><integer>{size}</integer><key>LastModified</key><integer>1765281600</integer><key>ProtectionClass</key><integer>{protectionClass}</integer>{keyRef}</dict>"
            + keyObject
            + "</array></dict></plist>";
        return Encoding.UTF8.GetBytes(xml);
    }

    private static byte[] Keybag(byte[] salt, int iter, byte[] dpsl, int dpic, byte[]? classKey)
    {
        var records = new List<byte>();
        void Add(string tag, byte[] value)
        {
            records.AddRange(Encoding.ASCII.GetBytes(tag));
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
            records.AddRange(length);
            records.AddRange(value);
        }

        static byte[] Int(int v)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, v);
            return b;
        }

        Add("VERS", Int(4));
        Add("TYPE", Int(1));
        Add("UUID", new byte[16]);
        Add("SALT", salt);
        Add("ITER", Int(iter));
        Add("DPSL", dpsl);
        Add("DPIC", Int(dpic));
        if (classKey is not null)
        {
            Add("UUID", new byte[16]);
            Add("CLAS", Int(3));
            Add("WRAP", Int(2));
            Add("KTYP", Int(0));
            Add("WPKY", classKey);
        }

        return [.. records];
    }

    private static byte[] ClassPrefix(int protectionClass)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, protectionClass);
        return b;
    }

    private static byte[] Encrypt(byte[] key, byte[] data, bool pkcs7)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], pkcs7 ? PaddingMode.PKCS7 : PaddingMode.Zeros);
    }
}
