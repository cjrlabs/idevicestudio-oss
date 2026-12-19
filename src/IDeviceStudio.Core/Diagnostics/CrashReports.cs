using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IDeviceStudio.Core.Diagnostics;

/// <summary>What a diagnostic report is about. Everything that is not a problem report is <see cref="Other"/>.</summary>
public enum CrashReportKind
{
    AppCrash,
    KernelPanic,
    Memory,
    Resource,
    Other,
}

/// <summary>
/// One file from the device's crash report folder (com.apple.crashreportcopymobile).
/// <paramref name="Path"/> is relative to that folder, e.g. "/Retired/JetsamEvent-….ips".
/// </summary>
public sealed record CrashReport(
    string Path,
    string FileName,
    CrashReportKind Kind,
    string Process,
    DateTimeOffset? Time,
    long Size,
    string? OsVersion)
{
    public bool IsProblem => Kind != CrashReportKind.Other;
}

/// <summary>An opened report. <paramref name="Analysis"/> is null for system logs and unreadable reports.</summary>
public sealed record CrashReportContent(string Text, CrashAnalysis? Analysis);

/// <summary>Crash reports on a device. Every call needs a paired device.</summary>
public interface ICrashReportService
{
    /// <summary>Moves pending reports into place, then lists all files, newest first.</summary>
    Task<IReadOnlyList<CrashReport>> ListAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>The report as readable text (JSON bodies indented; large files are cut) plus its analysis.</summary>
    Task<CrashReportContent> ReadAsync(string udid, CrashReport report, CancellationToken cancellationToken = default);

    /// <summary>Copies the reports into <paramref name="folder"/>. Returns the number of files written.</summary>
    Task<int> ExportAsync(string udid, IReadOnlyList<CrashReport> reports, string folder, CancellationToken cancellationToken = default);

    Task DeleteAsync(string udid, IReadOnlyList<CrashReport> reports, CancellationToken cancellationToken = default);
}

/// <summary>Turns a file name plus the first line of an .ips file into a <see cref="CrashReport"/>.</summary>
public static partial class CrashReportClassifier
{
    /// <summary>Enough for the one-line JSON header of an .ips file.</summary>
    public const int HeaderBytes = 4096;

    // bug_type values seen on devices. 109/309: app crash (legacy/JSON). 210: panic.
    // 198/298: JetsamEvent. 145 (disk writes), 202 (CPU), 142 (wakeups): resource limits.
    private static readonly string[] AppCrashTypes = ["109", "309"];
    private static readonly string[] PanicTypes = ["210"];
    private static readonly string[] MemoryTypes = ["198", "298"];
    private static readonly string[] ResourceTypes = ["142", "145", "202"];

    /// <summary>True when the header (first line) is worth reading for this file.</summary>
    public static bool HasHeader(string fileName) => StripSuffixes(fileName).EndsWith(".ips", StringComparison.OrdinalIgnoreCase);

    public static CrashReport Classify(string path, long size, DateTimeOffset? modified, ReadOnlySpan<byte> head = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fileName = path[(path.LastIndexOf('/') + 1)..];
        var header = ReadHeader(head);
        var stem = Stem(fileName);

        var kind = Kind(stem, fileName, header.BugType);
        var process = kind is CrashReportKind.AppCrash or CrashReportKind.Resource
            ? header.Name ?? header.AppName ?? ProcessFromStem(stem)
            : stem;

        return new CrashReport(path, fileName, kind, process, header.Timestamp ?? modified, size, header.OsVersion);
    }

    /// <summary>Readable text: the header line, then the JSON body indented. Other files unchanged.</summary>
    public static string FormatText(ReadOnlySpan<byte> content)
    {
        var newline = content.IndexOf((byte)'\n');
        if (newline < 0 || content[0] != (byte)'{')
        {
            return Encoding.UTF8.GetString(content);
        }

        var body = content[(newline + 1)..];
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            var buffer = new ArrayBufferWriter<byte>(body.Length * 2);
            // Display only (never HTML): keep "+", umlauts etc. readable instead of +.
            var options = new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            using (var writer = new Utf8JsonWriter(buffer, options))
            {
                document.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(content[..(newline + 1)]) + Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (JsonException)
        {
            return Encoding.UTF8.GetString(content);
        }
    }

    private static CrashReportKind Kind(string stem, string fileName, string? bugType)
    {
        if (Is(bugType, PanicTypes) || stem.StartsWith("panic", StringComparison.OrdinalIgnoreCase))
        {
            return CrashReportKind.KernelPanic;
        }

        if (Is(bugType, MemoryTypes) || stem.StartsWith("JetsamEvent", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("LowMemory", StringComparison.OrdinalIgnoreCase))
        {
            return CrashReportKind.Memory;
        }

        if (Is(bugType, ResourceTypes) || stem.Contains("_resource", StringComparison.OrdinalIgnoreCase))
        {
            return CrashReportKind.Resource;
        }

        // Old iOS (≤ 9) wrote plain-text .crash files without a JSON header.
        if (Is(bugType, AppCrashTypes) || (bugType is null && StripSuffixes(fileName).EndsWith(".crash", StringComparison.OrdinalIgnoreCase)))
        {
            return CrashReportKind.AppCrash;
        }

        return CrashReportKind.Other;
    }

    private static bool Is(string? bugType, string[] types) => bugType is not null && types.Contains(bugType);

    private static string StripSuffixes(string fileName)
        => fileName.EndsWith(".synced", StringComparison.OrdinalIgnoreCase) ? fileName[..^".synced".Length] : fileName;

    /// <summary>"lsd.diskwrites_resource-2026-11-15-230636.ips" → "lsd.diskwrites_resource".</summary>
    private static string Stem(string fileName)
    {
        var name = StripSuffixes(fileName);
        var dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            name = name[..dot];
        }

        var match = TimestampSuffix().Match(name);
        return match.Success && match.Index > 0 ? name[..match.Index] : name;
    }

    /// <summary>"lsd.diskwrites_resource" → "lsd". Process names may contain dots, resource kinds start at the last one.</summary>
    private static string ProcessFromStem(string stem)
    {
        var resource = stem.LastIndexOf('.');
        return resource > 0 && stem.EndsWith("_resource", StringComparison.OrdinalIgnoreCase) ? stem[..resource] : stem;
    }

    // -2026-11-15-230636 (crash reports) or -2026-11-16-04-42-17 (OTA logs).
    [GeneratedRegex(@"-\d{4}-\d{2}-\d{2}-\d{2}-?\d{2}-?\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampSuffix();

    private readonly record struct Header(string? BugType, string? Name, string? AppName, DateTimeOffset? Timestamp, string? OsVersion);

    /// <summary>Top-level string/number values of the first JSON line; anything unexpected gives an empty header.</summary>
    private static Header ReadHeader(ReadOnlySpan<byte> head)
    {
        var newline = head.IndexOf((byte)'\n');
        var line = newline >= 0 ? head[..newline] : head;
        if (line.IsEmpty || line[0] != (byte)'{')
        {
            return default;
        }

        string? bugType = null, name = null, appName = null, timestamp = null, os = null;
        try
        {
            var reader = new Utf8JsonReader(line);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1)
                {
                    continue;
                }

                var key = reader.GetString();
                if (!reader.Read())
                {
                    break;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                    continue;
                }

                var value = reader.TokenType switch
                {
                    JsonTokenType.String => reader.GetString(),
                    JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
                    _ => null,
                };

                switch (key)
                {
                    case "bug_type": bugType = value; break;
                    case "name": name = value; break;
                    case "app_name": appName = value; break;
                    case "timestamp": timestamp = value; break;
                    case "os_version": os = value; break;
                }
            }
        }
        catch (JsonException)
        {
            // A truncated header still yields whatever was read before the cut.
        }

        return new Header(bugType, Blank(name), Blank(appName), ParseTimestamp(timestamp), Blank(os));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>"2026-11-15 23:06:36.00 +0100".</summary>
    internal static DateTimeOffset? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // .NET wants the offset as +01:00.
        var space = value.LastIndexOf(' ');
        if (space > 0 && value.Length - space == 6)
        {
            value = string.Concat(value.AsSpan(0, value.Length - 2), ":", value.AsSpan(value.Length - 2));
        }

        string[] formats = ["yyyy-MM-dd HH:mm:ss.FFFF zzz", "yyyy-MM-dd HH:mm:ss zzz"];
        return DateTimeOffset.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)
            ? result
            : null;
    }
}
