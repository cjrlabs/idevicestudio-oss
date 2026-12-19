using System.Globalization;
using System.Text.RegularExpressions;
using IDeviceStudio.Core.Backup;

namespace IDeviceStudio.Backup;

/// <summary>
/// Parses idevicebackup2's terminal output: ANSI cursor codes, '\r'-separated progress lines
/// ("Backup [###...] 54%", "Status Moving 127 files"), file names ("Receiving …"), summary lines.
/// </summary>
internal static partial class BackupOutput
{
    /// <summary>Removes ANSI escape sequences (cursor moves, line clears).</summary>
    public static string StripAnsi(string line) => AnsiRegex().Replace(line, string.Empty);

    public static bool TryParseOverall(string line, out double fraction)
    {
        var match = OverallRegex().Match(line);
        fraction = match.Success ? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) / 100.0 : 0;
        return match.Success;
    }

    /// <summary>"Status     Moving 127 files" → "Moving 127 files"; empty status lines give null.</summary>
    public static string? TryParseStatus(string line)
    {
        var match = StatusRegex().Match(line);
        return match.Success && match.Groups[1].Length > 0 ? match.Groups[1].Value.Trim() : null;
    }

    public static BackupPhase? PhaseForStatus(string status)
        => status.StartsWith("Receiving", StringComparison.Ordinal) ? BackupPhase.Transferring
            : status.StartsWith("Moving", StringComparison.Ordinal) || status.StartsWith("Removing", StringComparison.Ordinal) ? BackupPhase.Finishing
            : null;

    /// <summary>"Received 645 files from device."</summary>
    public static int? TryParseFileCount(string line)
    {
        var match = ReceivedRegex().Match(line);
        return match.Success ? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Per-file lines: file names (personal) and per-file progress bars. Not logged.</summary>
    public static bool IsNoise(string line)
        => line.StartsWith("Receiving", StringComparison.Ordinal)
            || line.StartsWith("Sending", StringComparison.Ordinal)
            || line.StartsWith("Backup ", StringComparison.Ordinal) && line.Contains('[', StringComparison.Ordinal)
            || line.StartsWith("Status", StringComparison.Ordinal)
            || line.TrimStart().StartsWith('[');

    public static bool IsError(string line)
        => line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("Failed", StringComparison.Ordinal)
            || line.StartsWith("ErrorCode", StringComparison.Ordinal);

    /// <summary>Result of "encryption on|off" and "changepw" from their output lines.</summary>
    public static PasswordOutcome PasswordOutcomeFor(IReadOnlyList<string> lines)
    {
        if (lines.Any(l => l.Contains("successfully", StringComparison.Ordinal)))
        {
            return PasswordOutcome.Succeeded;
        }

        if (lines.Any(l => l.Contains("MBErrorDomain/207", StringComparison.Ordinal) || l.Contains("Invalid password", StringComparison.OrdinalIgnoreCase)))
        {
            return PasswordOutcome.WrongPassword;
        }

        return lines.Any(l => l.Contains("is already enabled", StringComparison.Ordinal) || l.Contains("is not enabled", StringComparison.Ordinal))
            ? PasswordOutcome.AlreadyInState
            : PasswordOutcome.Failed;
    }

    /// <summary>Right after another mobilebackup2 session the version exchange sometimes fails once (seen on iPadOS 26).</summary>
    public static bool IsTransient(IReadOnlyList<string> lines)
        => lines.Any(l => l.Contains("protocol version exchange", StringComparison.Ordinal));

    /// <summary>The tool can echo a password ("Backup password: …"); such lines never leave the runner unredacted.</summary>
    public static string RedactPassword(string line)
        => line.Contains("password:", StringComparison.OrdinalIgnoreCase) && !line.Contains("Invalid password", StringComparison.OrdinalIgnoreCase)
            ? line[..(line.IndexOf(':', StringComparison.Ordinal) + 1)] + " <redacted>"
            : line;

    /// <summary>UDIDs appear in paths ("…/00008101-000A1B2C3D4E5F60/Manifest.db") and messages.</summary>
    public static string Redact(string line) => UdidRegex().Replace(line, "<udid>");

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"^Backup\s+\[[#.]*\]\s+(\d{1,3})%")]
    private static partial Regex OverallRegex();

    [GeneratedRegex(@"^Status\s+(.*)$")]
    private static partial Regex StatusRegex();

    [GeneratedRegex(@"^Received (\d+) files? from device")]
    private static partial Regex ReceivedRegex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{8}-[0-9A-Fa-f]{16}|[0-9A-Fa-f]{40})\b")]
    private static partial Regex UdidRegex();
}
