using System.Buffers.Binary;
using System.Security.Cryptography;
using IDeviceStudio.Core.Backup;
using IDeviceStudio.Native.Plist;
using Microsoft.Data.Sqlite;

namespace IDeviceStudio.Backup.Browse;

/// <summary>
/// Reads mobilebackup2 folders: Manifest.plist (device, keybag), Manifest.db (file list; AES-256-CBC encrypted
/// with ManifestKey in encrypted backups). Decrypted data only lives in memory, except the decrypted Manifest.db,
/// which SQLite needs as a file: it goes to the temp folder and is deleted right after reading.
/// </summary>
public sealed class BackupBrowser : IBackupBrowser
{
    private readonly string _tempDirectory;

    /// <param name="tempDirectory">For the decrypted Manifest.db, deleted after reading.</param>
    public BackupBrowser(string tempDirectory) => _tempDirectory = tempDirectory;

    public Task<IReadOnlyList<BackupSummary>> ListAsync(string directory, CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<BackupSummary>>(
            () =>
            {
                if (!Directory.Exists(directory))
                {
                    return [];
                }

                var list = new List<BackupSummary>();
                foreach (var folder in Directory.EnumerateDirectories(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (TrySummarize(folder) is { } summary)
                    {
                        list.Add(summary);
                    }
                }

                return [.. list.OrderByDescending(s => s.LastBackup)];
            },
            cancellationToken);

    internal static BackupSummary? TrySummarize(string folder)
    {
        // Manifest.db since iOS 10, Manifest.mbdb before.
        if (!(File.Exists(Path.Combine(folder, "Manifest.db")) || File.Exists(Path.Combine(folder, "Manifest.mbdb")))
            || ReadPlist(Path.Combine(folder, "Manifest.plist")) is not { } manifest)
        {
            return null;
        }

        var lockdown = manifest["Lockdown"] as PlistDict;
        var statusPath = Path.Combine(folder, "Status.plist");
        var status = ReadPlist(statusPath);
        DateTimeOffset? last = status?.GetString("SnapshotState") == "finished" && status["Date"] is PlistDate date
            ? PlausibleDate(date.Value, statusPath)
            : null;
        return new BackupSummary(
            folder,
            Path.GetFileName(folder),
            lockdown?.GetString("DeviceName"),
            lockdown?.GetString("ProductType"),
            lockdown?.GetString("ProductVersion"),
            last,
            manifest.GetBoolean("IsEncrypted") == true);
    }

    /// <summary>The device writes the date with its own clock; one that was reset (seen: 1970 on an iPhone SE) falls back to the file time.</summary>
    internal static DateTimeOffset PlausibleDate(DateTimeOffset date, string statusPath)
        => date.Year >= 2007 ? date : new DateTimeOffset(File.GetLastWriteTimeUtc(statusPath), TimeSpan.Zero);

    public Task<IBackupArchive> OpenAsync(BackupSummary summary, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return Task.Run<IBackupArchive>(() => Open(summary, password, cancellationToken), cancellationToken);
    }

    private BackupArchive Open(BackupSummary summary, string? password, CancellationToken cancellationToken)
    {
        var manifest = ReadPlist(Path.Combine(summary.Path, "Manifest.plist")) ?? throw new InvalidDataException("Manifest.plist missing.");
        Dictionary<int, byte[]>? classKeys = null;
        var database = Path.Combine(summary.Path, "Manifest.db");
        if (!File.Exists(database) && Path.Combine(summary.Path, "Manifest.mbdb") is var mbdb && File.Exists(mbdb))
        {
            return OpenMbdb(summary, manifest, mbdb, password, cancellationToken);
        }

        string? decrypted = null;
        if (summary.IsEncrypted)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new BackupPasswordException("The backup is encrypted.");
            }

            var keybag = BackupKeybag.Parse((manifest["BackupKeyBag"] as PlistData ?? throw new InvalidDataException("No BackupKeyBag.")).Value.Span);
            classKeys = keybag.Unlock(password) ?? throw new BackupPasswordException("Wrong backup password.");
            var manifestKey = (manifest["ManifestKey"] as PlistData ?? throw new InvalidDataException("No ManifestKey.")).Value.ToArray();
            var key = UnwrapFileKey(classKeys, manifestKey) ?? throw new InvalidDataException("ManifestKey could not be unwrapped.");
            Directory.CreateDirectory(_tempDirectory);
            decrypted = Path.Combine(_tempDirectory, Guid.NewGuid().ToString("N") + ".db");
            File.WriteAllBytes(decrypted, DecryptAll(key, File.ReadAllBytes(database)));
            database = decrypted;
        }

        try
        {
            return new BackupArchive(summary, ReadEntries(database, cancellationToken, out var keys), keys, classKeys);
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException("Manifest.db could not be read.", ex);
        }
        finally
        {
            if (decrypted is not null)
            {
                SqliteConnection.ClearAllPools();
                File.Delete(decrypted);
            }
        }
    }

    private static List<BackupEntry> ReadEntries(string database, CancellationToken cancellationToken, out Dictionary<string, (byte[]? Key, int Class)> keys)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT fileID, domain, relativePath, flags, file FROM Files";
        using var reader = command.ExecuteReader();
        var entries = new List<BackupEntry>();
        keys = new Dictionary<string, (byte[]?, int)>(StringComparer.Ordinal);
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileId = reader.GetString(0);
            var kind = reader.GetInt32(3) switch
            {
                2 => BackupEntryKind.Directory,
                4 => BackupEntryKind.Symlink,
                _ => BackupEntryKind.File,
            };
            long size = 0;
            DateTimeOffset? modified = null;
            if (!reader.IsDBNull(4) && KeyedArchive.Parse((byte[])reader.GetValue(4)) is { } file)
            {
                size = file.GetInt64("Size") ?? 0;
                modified = file.GetInt64("LastModified") is > 0 and { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                if (kind == BackupEntryKind.File)
                {
                    keys[fileId] = (file.GetData("EncryptionKey"), (int)(file.GetInt64("ProtectionClass") ?? 0));
                }
            }

            entries.Add(new BackupEntry(fileId, reader.GetString(1), reader.GetString(2), kind, size, modified));
        }

        return entries;
    }

    /// <summary>iOS 9 and older: the file list itself is not encrypted, only the files.</summary>
    private static BackupArchive OpenMbdb(BackupSummary summary, PlistDict manifest, string mbdb, string? password, CancellationToken cancellationToken)
    {
        Dictionary<int, byte[]>? classKeys = null;
        if (summary.IsEncrypted)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new BackupPasswordException("The backup is encrypted.");
            }

            var keybag = BackupKeybag.Parse((manifest["BackupKeyBag"] as PlistData ?? throw new InvalidDataException("No BackupKeyBag.")).Value.Span);
            classKeys = keybag.Unlock(password) ?? throw new BackupPasswordException("Wrong backup password.");
        }

        var records = MbdbReader.Read(File.ReadAllBytes(mbdb), cancellationToken);
        var keys = new Dictionary<string, (byte[]? Key, int Class)>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (record.Entry.Kind == BackupEntryKind.File)
            {
                keys[record.Entry.FileId] = (record.EncryptionKey, record.ProtectionClass);
            }
        }

        return new BackupArchive(summary, [.. records.Select(r => r.Entry)], keys, classKeys);
    }

    /// <summary>4 bytes protection class (little endian), then the RFC 3394-wrapped key.</summary>
    internal static byte[]? UnwrapFileKey(Dictionary<int, byte[]> classKeys, ReadOnlySpan<byte> wrapped)
        => wrapped.Length > 4 && classKeys.TryGetValue(BinaryPrimitives.ReadInt32LittleEndian(wrapped), out var classKey)
            ? AesKeyWrap.Unwrap(classKey, wrapped[4..])
            : null;

    /// <summary>AES-256-CBC, IV zero, PKCS#7 padding stripped when present.</summary>
    internal static byte[] DecryptAll(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(data, new byte[16], PaddingMode.None);
        var pad = plain.Length > 0 ? plain[^1] : 0;
        return pad is > 0 and <= 16 && plain.AsSpan(plain.Length - pad).IndexOfAnyExcept((byte)pad) < 0 ? plain[..^pad] : plain;
    }

    private static PlistDict? ReadPlist(string path)
    {
        try
        {
            return File.Exists(path) ? PlistParser.Parse(File.ReadAllBytes(path)) as PlistDict : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private sealed class BackupArchive(BackupSummary summary, List<BackupEntry> entries, Dictionary<string, (byte[]? Key, int Class)> keys, Dictionary<int, byte[]>? classKeys) : IBackupArchive
    {
        public BackupSummary Summary { get; } = summary;

        public IReadOnlyList<BackupEntry> Entries { get; } = entries;

        public async Task ExtractAsync(BackupEntry entry, Stream destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentNullException.ThrowIfNull(destination);
            // iOS 10+: one subfolder per first two hex digits; older backups keep all files in the root.
            var source = Path.Combine(Summary.Path, entry.FileId[..2], entry.FileId);
            if (!File.Exists(source))
            {
                source = Path.Combine(Summary.Path, entry.FileId);
            }

            if (!File.Exists(source))
            {
                throw new FileNotFoundException("The file is listed but not stored in the backup.", entry.FileId);
            }

            var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (input.ConfigureAwait(false))
            {
                if (classKeys is null)
                {
                    await input.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                    return;
                }

                var key = keys.TryGetValue(entry.FileId, out var wrapped) && wrapped.Key is { } k ? UnwrapFileKey(classKeys, k) : null;
                if (key is null)
                {
                    throw new InvalidDataException("No key for this file.");
                }

                using var aes = Aes.Create();
                aes.Key = key;
                aes.IV = new byte[16];

                // PKCS#7: the stored file decides the length, not the manifest's Size. SQLite databases change
                // while the device backs them up, so Size is often stale (19 of 639 files on an iPhone XR).
                aes.Padding = PaddingMode.PKCS7;
                using var decryptor = aes.CreateDecryptor();
                var crypto = new CryptoStream(input, decryptor, CryptoStreamMode.Read);
                await using (crypto.ConfigureAwait(false))
                {
                    await crypto.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
