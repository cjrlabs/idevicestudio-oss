using System.Globalization;
using IDeviceStudio.Core.Backup;
using Microsoft.Data.Sqlite;

namespace IDeviceStudio.Backup.Contacts;

/// <summary>
/// AddressBook.sqlitedb (ABPerson, ABMultiValue, ABMultiValueLabel, ABMultiValueEntry/-Key) and
/// AddressBookImages.sqlitedb (ABFullSizeImage). The databases are extracted to the temp folder (decrypted for
/// encrypted backups) and deleted right after reading.
/// </summary>
public sealed class AddressBookReader : IContactReader
{
    internal const string Domain = "HomeDomain";
    internal const string DatabasePath = "Library/AddressBook/AddressBook.sqlitedb";
    internal const string ImagesPath = "Library/AddressBook/AddressBookImages.sqlitedb";

    // ABMultiValue.property
    private const int PropertyPhone = 3;
    private const int PropertyEmail = 4;
    private const int PropertyAddress = 5;
    private const int PropertyUrl = 22;

    /// <summary>CFAbsoluteTime epoch.</summary>
    private static readonly DateTime s_epoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _tempDirectory;

    public AddressBookReader(string tempDirectory) => _tempDirectory = tempDirectory;

    public bool HasContacts(IBackupArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        return Find(archive, DatabasePath) is not null;
    }

    public async Task<IReadOnlyList<Contact>> ReadAsync(IBackupArchive archive, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var database = Find(archive, DatabasePath) ?? throw new InvalidDataException("The backup has no address book.");
        var folder = Path.Combine(_tempDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var main = await ExtractWithJournalAsync(archive, database, folder, "AddressBook.sqlitedb", cancellationToken).ConfigureAwait(false);
            string? images = null;
            if (Find(archive, ImagesPath) is { } imageEntry)
            {
                images = await ExtractWithJournalAsync(archive, imageEntry, folder, "AddressBookImages.sqlitedb", cancellationToken).ConfigureAwait(false);
            }

            return await Task.Run(() => Read(main, images), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static BackupEntry? Find(IBackupArchive archive, string path)
        => archive.Entries.FirstOrDefault(e => e.Kind == BackupEntryKind.File && e.Domain == Domain && e.RelativePath == path);

    /// <summary>Extracts the database and its -wal next to it, so SQLite applies changes not yet checkpointed.</summary>
    private static async Task<string> ExtractWithJournalAsync(IBackupArchive archive, BackupEntry entry, string folder, string name, CancellationToken cancellationToken)
    {
        var target = Path.Combine(folder, name);
        await ExtractAsync(archive, entry, target, cancellationToken).ConfigureAwait(false);
        if (Find(archive, entry.RelativePath + "-wal") is { } wal)
        {
            try
            {
                await ExtractAsync(archive, wal, target + "-wal", cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
            }
        }

        return target;
    }

    private static async Task ExtractAsync(IBackupArchive archive, BackupEntry entry, string path, CancellationToken cancellationToken)
    {
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await using (output.ConfigureAwait(false))
        {
            await archive.ExtractAsync(entry, output, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static List<Contact> Read(string database, string? images)
    {
        // ReadWrite (not ReadOnly): SQLite needs it to apply the -wal of our private temp copy.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open();
        var columns = Columns(connection, "ABPerson");
        string Col(string name) => columns.Contains(name) ? name : "NULL";

        var labels = new Dictionary<long, string>();
        if (Columns(connection, "ABMultiValueLabel").Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT ROWID, value FROM ABMultiValueLabel";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(1))
                {
                    labels[reader.GetInt64(0)] = CleanLabel(reader.GetString(1));
                }
            }
        }

        var keys = new Dictionary<long, string>();
        if (Columns(connection, "ABMultiValueEntryKey").Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT ROWID, value FROM ABMultiValueEntryKey";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(1))
                {
                    keys[reader.GetInt64(0)] = reader.GetString(1);
                }
            }
        }

        // Address parts: parent (ABMultiValue.UID) → key → value.
        var addressParts = new Dictionary<long, Dictionary<string, string>>();
        if (Columns(connection, "ABMultiValueEntry").Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT parent_id, key, value FROM ABMultiValueEntry";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(2) || !keys.TryGetValue(reader.GetInt64(1), out var key))
                {
                    continue;
                }

                var parent = reader.GetInt64(0);
                if (!addressParts.TryGetValue(parent, out var parts))
                {
                    addressParts[parent] = parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                parts[key] = reader.GetString(2);
            }
        }

        var values = new Dictionary<long, List<(int Property, string? Label, string? Value, long Uid)>>();
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT UID, record_id, property, label, value FROM ABMultiValue ORDER BY UID";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var record = reader.GetInt64(1);
                if (!values.TryGetValue(record, out var list))
                {
                    values[record] = list = [];
                }

                string? label = reader.IsDBNull(3) ? null : labels.GetValueOrDefault(reader.GetInt64(3));
                list.Add((reader.GetInt32(2), label, reader.IsDBNull(4) ? null : reader.GetValue(4)?.ToString(), reader.GetInt64(0)));
            }
        }

        var photos = images is null ? [] : ReadPhotos(images);

        var contacts = new List<Contact>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT ROWID, {Col("Prefix")}, {Col("First")}, {Col("Middle")}, {Col("Last")}, {Col("Suffix")}, {Col("Nickname")}, "
                + $"{Col("Organization")}, {Col("Department")}, {Col("JobTitle")}, {Col("Note")}, {Col("Birthday")} FROM ABPerson ORDER BY ROWID";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetValue(i)?.ToString() is { Length: > 0 } s ? s : null;
                var list = values.GetValueOrDefault(id) ?? [];
                var (birthday, hasYear) = ParseBirthday(Text(11));
                var contact = new Contact
                {
                    Prefix = Text(1),
                    GivenName = Text(2),
                    MiddleName = Text(3),
                    FamilyName = Text(4),
                    Suffix = Text(5),
                    Nickname = Text(6),
                    Organization = Text(7),
                    Department = Text(8),
                    JobTitle = Text(9),
                    Note = Text(10),
                    Birthday = birthday,
                    BirthdayHasYear = hasYear,
                    Phones = [.. Values(list, PropertyPhone)],
                    Emails = [.. Values(list, PropertyEmail)],
                    Urls = [.. Values(list, PropertyUrl)],
                    Addresses = [.. list.Where(v => v.Property == PropertyAddress).Select(v => Address(v.Label, addressParts.GetValueOrDefault(v.Uid))).OfType<ContactAddress>()],
                    Photo = photos.GetValueOrDefault(id),
                };
                if (contact.DisplayName.Length > 0)
                {
                    contacts.Add(contact);
                }
            }
        }

        return [.. contacts.OrderBy(c => c.FamilyName ?? c.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.GivenName, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static IEnumerable<ContactValue> Values(List<(int Property, string? Label, string? Value, long Uid)> list, int property)
        => list.Where(v => v.Property == property && !string.IsNullOrWhiteSpace(v.Value)).Select(v => new ContactValue(v.Label, v.Value!));

    private static ContactAddress? Address(string? label, Dictionary<string, string>? parts)
    {
        if (parts is null || parts.Count == 0)
        {
            return null;
        }

        return new ContactAddress(label, parts.GetValueOrDefault("Street"), parts.GetValueOrDefault("City"), parts.GetValueOrDefault("State"), parts.GetValueOrDefault("ZIP"), parts.GetValueOrDefault("Country"));
    }

    private static Dictionary<long, byte[]> ReadPhotos(string images)
    {
        var photos = new Dictionary<long, byte[]>();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = images, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open();
        if (Columns(connection, "ABFullSizeImage").Count == 0)
        {
            return photos;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT record_id, data FROM ABFullSizeImage";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(1) && reader.GetValue(1) is byte[] { Length: > 3 } data && data[0] == 0xFF && data[1] == 0xD8)
            {
                photos[reader.GetInt64(0)] = data;
            }
        }

        return photos;
    }

    private static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info($table)";
        command.Parameters.AddWithValue("$table", table);
        using var reader = command.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    /// <summary>"_$!&lt;Mobile&gt;!$_" → "Mobile"; custom labels stay as typed.</summary>
    internal static string CleanLabel(string label)
        => label.StartsWith("_$!<", StringComparison.Ordinal) && label.EndsWith(">!$_", StringComparison.Ordinal) ? label[4..^4] : label;

    /// <summary>Seconds since 2001 (as text). Year 1604 means "no year" (Contacts' convention).</summary>
    internal static (DateOnly? Date, bool HasYear) ParseBirthday(string? value)
    {
        if (value is null || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return (null, true);
        }

        // Stored at noon-ish UTC of the day; round to the nearest day so time zones do not shift it.
        var date = DateOnly.FromDateTime(s_epoch.AddSeconds(seconds).AddHours(12));
        return (date, date.Year != 1604);
    }
}
