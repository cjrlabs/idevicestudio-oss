using IDeviceStudio.Backup.Contacts;
using IDeviceStudio.Core.Backup;
using Microsoft.Data.Sqlite;

namespace IDeviceStudio.Backup.Tests;

public sealed class ContactTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ids-contacts-" + Guid.NewGuid().ToString("N"));

    public ContactTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Reads_names_values_addresses_birthday_and_photo()
    {
        var (db, images) = CreateAddressBook();
        var contacts = AddressBookReader.Read(db, images);

        Assert.Equal(2, contacts.Count);
        var erika = Assert.Single(contacts, c => c.GivenName == "Erika");
        Assert.Equal("Mustermann", erika.FamilyName);
        Assert.Equal("Beispiel GmbH", erika.Organization);
        Assert.Equal([new ContactValue("Mobile", "+49 170 1234567"), new ContactValue("Lieblingsnummer", "030 123")], erika.Phones);
        Assert.Equal("erika@example.com", Assert.Single(erika.Emails).Value);
        var address = Assert.Single(erika.Addresses);
        Assert.Equal(("Home", "Musterstraße 1", "Berlin", "10115"), (address.Label, address.Street, address.City, address.PostalCode));
        Assert.Equal(new DateOnly(1985, 6, 15), erika.Birthday);
        Assert.True(erika.BirthdayHasYear);
        Assert.NotNull(erika.Photo);

        var max = Assert.Single(contacts, c => c.GivenName == "Max");
        Assert.Equal(new DateOnly(1604, 3, 1), max.Birthday);
        Assert.False(max.BirthdayHasYear);
    }

    [Fact]
    public void VCard_escapes_folds_and_groups_custom_labels()
    {
        var contact = new Contact
        {
            GivenName = "Erika",
            FamilyName = "Mustermann",
            Note = "Line one\nLine two; with, separators",
            Phones = [new ContactValue("Mobile", "+49 170 1234567"), new ContactValue("Lieblingsnummer", "030 123")],
            Birthday = new DateOnly(1604, 3, 1),
            BirthdayHasYear = false,
            Photo = new byte[200],
        };

        var vcard = ContactExport.ToVCard([contact]);

        Assert.Contains("N:Mustermann;Erika;;;\r\n", vcard, StringComparison.Ordinal);
        Assert.Contains("TEL;TYPE=CELL,VOICE:+49 170 1234567\r\n", vcard, StringComparison.Ordinal);
        Assert.Contains("item1.TEL;TYPE=VOICE:030 123\r\nitem1.X-ABLabel:Lieblingsnummer\r\n", vcard, StringComparison.Ordinal);
        Assert.Contains(@"NOTE:Line one\nLine two\; with\, separators", vcard, StringComparison.Ordinal);
        Assert.Contains("BDAY;X-APPLE-OMIT-YEAR=1604:1604-03-01", vcard, StringComparison.Ordinal);
        Assert.All(vcard.Split("\r\n"), line => Assert.True(System.Text.Encoding.UTF8.GetByteCount(line) <= 75));
    }

    [Fact]
    public void Csv_quotes_values_with_separators()
    {
        var csv = ContactExport.ToCsv([new Contact { GivenName = "Erika", Organization = "Beispiel, GmbH", Note = "say \"hi\"" }]);
        var row = csv.Split("\r\n")[1];
        Assert.StartsWith("Erika,,,,\"Beispiel, GmbH\",", row, StringComparison.Ordinal);
        Assert.EndsWith(",\"say \"\"hi\"\"\"", row, StringComparison.Ordinal);
    }

    [Fact]
    public void Labels_and_birthdays_parse()
    {
        Assert.Equal("Mobile", AddressBookReader.CleanLabel("_$!<Mobile>!$_"));
        Assert.Equal("Oma", AddressBookReader.CleanLabel("Oma"));
        Assert.Equal((null, true), AddressBookReader.ParseBirthday(null));
    }

    /// <summary>The tables and columns iOS uses, with two people.</summary>
    private (string Db, string Images) CreateAddressBook()
    {
        var db = Path.Combine(_folder, "AddressBook.sqlitedb");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            c.Open();
            Exec(c, """
                CREATE TABLE ABPerson (ROWID INTEGER PRIMARY KEY, First TEXT, Last TEXT, Middle TEXT, Organization TEXT, Department TEXT, Note TEXT, Birthday TEXT, JobTitle TEXT, Nickname TEXT, Prefix TEXT, Suffix TEXT);
                CREATE TABLE ABMultiValue (UID INTEGER PRIMARY KEY, record_id INTEGER, property INTEGER, identifier INTEGER, label INTEGER, value TEXT);
                CREATE TABLE ABMultiValueLabel (value TEXT);
                CREATE TABLE ABMultiValueEntry (parent_id INTEGER, key INTEGER, value TEXT);
                CREATE TABLE ABMultiValueEntryKey (value TEXT);
                INSERT INTO ABMultiValueLabel (ROWID, value) VALUES (1, '_$!<Mobile>!$_'), (2, '_$!<Home>!$_'), (3, 'Lieblingsnummer');
                INSERT INTO ABMultiValueEntryKey (ROWID, value) VALUES (1, 'Street'), (2, 'City'), (3, 'ZIP'), (4, 'Country');
                INSERT INTO ABPerson (ROWID, First, Last, Organization, Birthday) VALUES (1, 'Erika', 'Mustermann', 'Beispiel GmbH', '-490665600');
                INSERT INTO ABPerson (ROWID, First, Birthday) VALUES (2, 'Max', '-12522988800');
                INSERT INTO ABPerson (ROWID) VALUES (3);
                INSERT INTO ABMultiValue VALUES (10, 1, 3, 0, 1, '+49 170 1234567'), (11, 1, 3, 1, 3, '030 123'), (12, 1, 4, 0, 2, 'erika@example.com'), (13, 1, 5, 0, 2, NULL);
                INSERT INTO ABMultiValueEntry VALUES (13, 1, 'Musterstraße 1'), (13, 2, 'Berlin'), (13, 3, '10115'), (13, 4, 'Deutschland');
                """);
        }

        var images = Path.Combine(_folder, "AddressBookImages.sqlitedb");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = images, Pooling = false }.ToString()))
        {
            c.Open();
            Exec(c, "CREATE TABLE ABFullSizeImage (record_id INTEGER, data BLOB)");
            using var insert = c.CreateCommand();
            insert.CommandText = "INSERT INTO ABFullSizeImage VALUES (1, $data)";
            insert.Parameters.AddWithValue("$data", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0 });
            insert.ExecuteNonQuery();
        }

        return (db, images);
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
