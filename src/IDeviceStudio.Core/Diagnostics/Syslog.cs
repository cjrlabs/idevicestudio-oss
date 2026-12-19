using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IDeviceStudio.Core.Diagnostics;

/// <summary>Syslog priority as written in the line ("&lt;Notice&gt;"). Ordered by severity.</summary>
public enum SyslogLevel
{
    Unknown,
    Debug,
    Info,
    Notice,
    Warning,
    Error,
    Fault,
    Critical,
    Alert,
    Emergency,
}

/// <summary>One device log entry. <paramref name="Message"/> may span several lines.</summary>
public sealed record SyslogEntry(
    DateTime? Time,
    string TimeText,
    string Process,
    string? Library,
    int? Pid,
    SyslogLevel Level,
    string Message,
    string Raw)
{
    public bool IsError => Level >= SyslogLevel.Error;

    public bool IsWarning => Level == SyslogLevel.Warning;

    /// <summary>First line only, for list rows.</summary>
    public string Summary
    {
        get
        {
            var newline = Message.IndexOf('\n', StringComparison.Ordinal);
            return (newline < 0 ? Message : Message[..newline]).TrimStart();
        }
    }

    /// <summary>"proc(lib)[pid]" as in the raw line, for expert mode.</summary>
    public string ProcessDetail
        => Process
        + (string.IsNullOrEmpty(Library) ? string.Empty : "(" + Library + ")")
        + (Pid is { } pid ? "[" + pid.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]" : string.Empty);

    public bool Matches(string filter)
        => Process.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || Message.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || (Library?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>The device log, live. Every call needs a paired device.</summary>
public interface ISyslogService
{
    /// <summary>
    /// Streams log entries in small batches until cancelled. Throws when the connection is lost
    /// (unplugged, restarted) or the device is not trusted.
    /// </summary>
    IAsyncEnumerable<IReadOnlyList<SyslogEntry>> StreamAsync(string udid, CancellationToken cancellationToken = default);
}

/// <summary>
/// Turns the syslog_relay byte stream into entries. Each entry ends with "\n\0"; continuation
/// lines of multi-line messages end with "\n" only. Without NUL bytes the next header line starts
/// a new entry. Not thread-safe.
/// </summary>
public sealed partial class SyslogParser
{
    private readonly List<byte> _line = new(512);
    private readonly int _year;
    private Pending? _pending;

    public SyslogParser(int? year = null)
    {
        _year = year ?? DateTime.Now.Year;
    }

    /// <summary>Parses <paramref name="data"/>; completed entries are added to <paramref name="output"/>.</summary>
    public void Feed(ReadOnlySpan<byte> data, List<SyslogEntry> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var b in data)
        {
            switch (b)
            {
                case (byte)'\n':
                    EndLine(output);
                    break;
                case 0:
                    // Entry separator. A line without '\n' before it still belongs to the entry.
                    if (_line.Count > 0)
                    {
                        EndLine(output);
                    }

                    Flush(output);
                    break;
                default:
                    _line.Add(b);
                    break;
            }
        }
    }

    /// <summary>Emits the entry in progress (call when the stream is idle or ends).</summary>
    public void Flush(List<SyslogEntry> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (_pending is { } pending)
        {
            output.Add(pending.ToEntry());
            _pending = null;
        }
    }

    private void EndLine(List<SyslogEntry> output)
    {
        var text = VisDecode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_line));
        _line.Clear();

        var match = Header().Match(text);
        if (match.Success)
        {
            Flush(output);
            _pending = new Pending(Parse(match, text));
            return;
        }

        if (_pending is { } pending)
        {
            pending.Append(text);
        }
        else if (text.Length > 0)
        {
            // Stream started mid-entry or a line we don't understand: keep it, as plain text.
            _pending = new Pending(new SyslogEntry(null, string.Empty, string.Empty, null, null, SyslogLevel.Unknown, text, text));
        }
    }

    private SyslogEntry Parse(Match match, string raw)
    {
        var timeText = match.Groups["time"].Value;
        DateTime? time = DateTime.TryParseExact(
            $"{_year} {timeText}",
            ["yyyy MMM d HH:mm:ss", "yyyy MMM  d HH:mm:ss"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowInnerWhite,
            out var parsed) ? parsed : null;

        var library = match.Groups["lib"].Success ? match.Groups["lib"].Value : null;
        var level = Enum.TryParse<SyslogLevel>(match.Groups["level"].Value, ignoreCase: true, out var l) ? l : SyslogLevel.Unknown;
        int? pid = int.TryParse(match.Groups["pid"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null;

        return new SyslogEntry(
            time,
            time?.ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? timeText,
            match.Groups["proc"].Value,
            string.IsNullOrEmpty(library) ? null : library,
            pid,
            level,
            match.Groups["msg"].Value,
            raw);
    }

    /// <summary>
    /// Undoes vis(3) encoding: "\M-x" (x | 0x80), "\M^x" (meta control), "\^x" (control),
    /// "\ddd" (octal). Bytes are then read as UTF-8, so "\M-C\M-$" becomes "ä".
    /// </summary>
    internal static string VisDecode(ReadOnlySpan<byte> input)
    {
        if (input.IndexOf((byte)'\\') < 0)
        {
            return Encoding.UTF8.GetString(input);
        }

        var output = new byte[input.Length];
        var n = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var b = input[i];
            if (b == (byte)'\\' && i + 1 < input.Length)
            {
                var rest = input[(i + 1)..];
                if (rest.Length >= 3 && rest[0] == (byte)'M' && rest[1] == (byte)'-')
                {
                    output[n++] = (byte)(rest[2] | 0x80);
                    i += 3;
                    continue;
                }

                if (rest.Length >= 3 && rest[0] == (byte)'M' && rest[1] == (byte)'^')
                {
                    output[n++] = (byte)((rest[2] == (byte)'?' ? 0x7f : rest[2] & 0x1f) | 0x80);
                    i += 3;
                    continue;
                }

                if (rest.Length >= 2 && rest[0] == (byte)'^')
                {
                    output[n++] = (byte)(rest[1] == (byte)'?' ? 0x7f : rest[1] & 0x1f);
                    i += 2;
                    continue;
                }

                if (rest.Length >= 3 && IsOctal(rest[0]) && IsOctal(rest[1]) && IsOctal(rest[2]))
                {
                    output[n++] = (byte)(((rest[0] - '0') << 6) | ((rest[1] - '0') << 3) | (rest[2] - '0'));
                    i += 3;
                    continue;
                }
            }

            output[n++] = b;
        }

        return Encoding.UTF8.GetString(output, 0, n);
    }

    private static bool IsOctal(byte b) => b is >= (byte)'0' and <= (byte)'7';

    // "Nov 21 10:40:40 iPhone von Max biomesyncd(libxpc.dylib)[123] <Notice>: text".
    // The device name may contain spaces, the process (with optional library) may not.
    [GeneratedRegex(
        @"^(?<time>[A-Z][a-z]{2} {1,2}\d{1,2} \d{2}:\d{2}:\d{2}) .+? (?<proc>[^\s\[\(]+)(?:\((?<lib>[^)]*)\))?\[(?<pid>\d+)\] <(?<level>[A-Za-z]+)>: ?(?<msg>.*)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    private sealed class Pending(SyslogEntry entry)
    {
        private StringBuilder? _message;
        private StringBuilder? _raw;

        public void Append(string line)
        {
            _message ??= new StringBuilder(entry.Message);
            _raw ??= new StringBuilder(entry.Raw);
            _message.Append('\n').Append(line);
            _raw.Append('\n').Append(line);
        }

        public SyslogEntry ToEntry() => _message is null
            ? entry
            : entry with { Message = _message.ToString(), Raw = _raw!.ToString() };
    }
}
