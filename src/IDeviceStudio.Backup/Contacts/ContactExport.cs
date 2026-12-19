using System.Globalization;
using System.Text;
using IDeviceStudio.Core.Backup;

namespace IDeviceStudio.Backup.Contacts;

/// <summary>vCard 3.0 (what Contacts on iOS/macOS, Google and Outlook import) and CSV.</summary>
public static class ContactExport
{
    public static string ToVCard(IEnumerable<Contact> contacts)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        var text = new StringBuilder();
        foreach (var contact in contacts)
        {
            var item = 0;
            var lines = new List<string>
            {
                "BEGIN:VCARD",
                "VERSION:3.0",
                $"N:{Escape(contact.FamilyName)};{Escape(contact.GivenName)};{Escape(contact.MiddleName)};{Escape(contact.Prefix)};{Escape(contact.Suffix)}",
                $"FN:{Escape(contact.DisplayName)}",
            };
            if (contact.Nickname is { } nick)
            {
                lines.Add($"NICKNAME:{Escape(nick)}");
            }

            if (contact.Organization is not null || contact.Department is not null)
            {
                lines.Add($"ORG:{Escape(contact.Organization)};{Escape(contact.Department)}");
            }

            if (contact.JobTitle is { } title)
            {
                lines.Add($"TITLE:{Escape(title)}");
            }

            foreach (var phone in contact.Phones)
            {
                Add(lines, ref item, "TEL", PhoneTypes(phone.Label), phone.Label, Escape(phone.Value));
            }

            foreach (var mail in contact.Emails)
            {
                Add(lines, ref item, "EMAIL", "INTERNET" + PlaceType(mail.Label), mail.Label, Escape(mail.Value));
            }

            foreach (var address in contact.Addresses)
            {
                Add(lines, ref item, "ADR", PlaceType(address.Label).TrimStart(','), address.Label,
                    $";;{Escape(address.Street)};{Escape(address.City)};{Escape(address.Region)};{Escape(address.PostalCode)};{Escape(address.Country)}");
            }

            foreach (var url in contact.Urls)
            {
                Add(lines, ref item, "URL", PlaceType(url.Label).TrimStart(','), url.Label, Escape(url.Value));
            }

            if (contact.Birthday is { } birthday)
            {
                lines.Add(contact.BirthdayHasYear
                    ? "BDAY:" + birthday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : "BDAY;X-APPLE-OMIT-YEAR=1604:1604-" + birthday.ToString("MM-dd", CultureInfo.InvariantCulture));
            }

            if (contact.Note is { } note)
            {
                lines.Add($"NOTE:{Escape(note)}");
            }

            if (contact.Photo is { } photo)
            {
                lines.Add("PHOTO;ENCODING=b;TYPE=JPEG:" + Convert.ToBase64String(photo));
            }

            lines.Add("END:VCARD");
            foreach (var line in lines)
            {
                Fold(text, line);
            }
        }

        return text.ToString();
    }

    /// <summary>One row per contact; columns most importers map by name. Values with separators are quoted.</summary>
    public static string ToCsv(IEnumerable<Contact> contacts)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        var text = new StringBuilder();
        string[] header = ["First Name", "Middle Name", "Last Name", "Nickname", "Organization", "Department", "Job Title",
            "Phone 1", "Phone 1 Label", "Phone 2", "Phone 2 Label", "Phone 3", "Phone 3 Label",
            "E-mail 1", "E-mail 2", "E-mail 3", "Address", "Website", "Birthday", "Notes"];
        text.AppendJoin(',', header.Select(Quote)).Append("\r\n");
        foreach (var c in contacts)
        {
            string? Phone(int i) => At(c.Phones, i)?.Value;
            string? PhoneLabel(int i) => At(c.Phones, i)?.Label;
            var address = At(c.Addresses, 0) is { } a
                ? string.Join(", ", new[] { a.Street, string.Join(' ', new[] { a.PostalCode, a.City }.Where(p => p is not null)), a.Region, a.Country }.Where(p => !string.IsNullOrWhiteSpace(p)))
                : null;
            string? birthday = c.Birthday is { } b ? (c.BirthdayHasYear ? b.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : b.ToString("--MM-dd", CultureInfo.InvariantCulture)) : null;
            string?[] row = [c.GivenName, c.MiddleName, c.FamilyName, c.Nickname, c.Organization, c.Department, c.JobTitle,
                Phone(0), PhoneLabel(0), Phone(1), PhoneLabel(1), Phone(2), PhoneLabel(2),
                At(c.Emails, 0)?.Value, At(c.Emails, 1)?.Value, At(c.Emails, 2)?.Value,
                address, At(c.Urls, 0)?.Value, birthday, c.Note];
            text.AppendJoin(',', row.Select(Quote)).Append("\r\n");
        }

        return text.ToString();
    }

    private static T? At<T>(IReadOnlyList<T> list, int index)
        where T : class
        => index < list.Count ? list[index] : null;

    private static void Add(List<string> lines, ref int item, string name, string types, string? label, string value)
    {
        var typePart = types.Length > 0 ? ";TYPE=" + types : string.Empty;
        if (label is not null && !IsKnownLabel(label))
        {
            // Apple's grouping for custom labels.
            item++;
            lines.Add($"item{item}.{name}{typePart}:{value}");
            lines.Add($"item{item}.X-ABLabel:{Escape(label)}");
        }
        else
        {
            lines.Add($"{name}{typePart}:{value}");
        }
    }

    private static bool IsKnownLabel(string label) => label is "Mobile" or "iPhone" or "Home" or "Work" or "Main" or "HomeFAX" or "WorkFAX" or "OtherFAX" or "Pager" or "Other" or "HomePage";

    private static string PhoneTypes(string? label) => label switch
    {
        "Mobile" or "iPhone" => "CELL,VOICE",
        "Home" => "HOME,VOICE",
        "Work" => "WORK,VOICE",
        "Main" => "MAIN",
        "HomeFAX" => "HOME,FAX",
        "WorkFAX" => "WORK,FAX",
        "OtherFAX" => "FAX",
        "Pager" => "PAGER",
        _ => "VOICE",
    };

    private static string PlaceType(string? label) => label switch
    {
        "Home" => ",HOME",
        "Work" => ",WORK",
        _ => string.Empty,
    };

    /// <summary>vCard 3.0 text escaping.</summary>
    internal static string Escape(string? value) => value is null ? string.Empty : value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r\n", "\\n", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal);

    /// <summary>Lines longer than 75 octets continue on the next line after CRLF + space (never inside a UTF-8 character).</summary>
    private static void Fold(StringBuilder text, string line)
    {
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (bytes + size > 75)
            {
                text.Append("\r\n ");
                bytes = 1;
            }

            text.Append(rune.ToString());
            bytes += size;
        }

        text.Append("\r\n");
    }

    private static string Quote(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
