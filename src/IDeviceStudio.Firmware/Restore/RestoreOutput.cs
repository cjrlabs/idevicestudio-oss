using System.Globalization;
using System.Text.RegularExpressions;
using IDeviceStudio.Core.Firmware;

namespace IDeviceStudio.Firmware.Restore;

/// <summary>Parses and redacts idevicerestore output.</summary>
internal static partial class RestoreOutput
{
    private const string Redacted = "<redacted>";

    /// <summary>"progress: 2 0.540026" (stderr, real time).</summary>
    public static bool TryParseProgress(string line, out int step, out double fraction)
    {
        step = 0;
        fraction = 0;
        var match = ProgressPattern().Match(line);
        return match.Success
            && int.TryParse(match.Groups[1].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out step)
            && double.TryParse(match.Groups[2].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction);
    }

    public static RestoreStage StageFor(int step) => step switch
    {
        0 or 1 => RestoreStage.StartingRestore,
        2 => RestoreStage.CopyingSystem,
        3 => RestoreStage.VerifyingSystem,
        _ => RestoreStage.UpdatingFirmware,
    };

    /// <summary>
    /// Removes device identifiers: ECID/UniqueChipID/IMEI/UDID (long hex or decimal runs), the serial number,
    /// nonces (printed as spaced bytes) and labelled values.
    /// </summary>
    public static string Redact(string line)
    {
        line = NonceLine().Replace(line, "$1 " + Redacted);
        line = SerialLine().Replace(line, "$1 " + Redacted);
        line = LabelledValue().Replace(line, "$1" + Redacted);
        return LongNumber().Replace(line, Redacted);
    }

    /// <summary>Lines that explain a failure.</summary>
    public static bool IsErrorLine(string line)
        => line.StartsWith("ERROR", StringComparison.Ordinal)
            || line.Contains("FAILED", StringComparison.Ordinal)
            || line.StartsWith("Unable to", StringComparison.Ordinal)
            || line.StartsWith("Failed to", StringComparison.Ordinal)
            || line.StartsWith("Device failed", StringComparison.Ordinal);

    [GeneratedRegex(@"^progress:\s+(\d+)\s+([0-9.]+)\s*$")]
    private static partial Regex ProgressPattern();

    [GeneratedRegex(@"(Nonce[^.]*\.\.\.).*$", RegexOptions.IgnoreCase)]
    private static partial Regex NonceLine();

    [GeneratedRegex(@"(serial number(?: is)?:?).*$", RegexOptions.IgnoreCase)]
    private static partial Regex SerialLine();

    [GeneratedRegex(@"\b((?:ECID|SRNM|SNON|NONC|IMEI|MEID|UDID|UniqueChipID|SerialNumber)\s*[:=]\s*)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex LabelledValue();

    [GeneratedRegex(@"\b(?:0x)?[0-9A-Fa-f]{11,}\b")]
    private static partial Regex LongNumber();
}
