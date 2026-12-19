namespace IDeviceStudio.Core.Devices;

/// <summary>
/// Supported iOS range of 1.0: iOS 6 and newer (decided after the full test, 2026-12-11). Older devices (iOS 3 on
/// iPhone 2G/3G) get the basics only; backup, restart/shut down and the DFU guide are disabled there. Full support
/// for them belongs to the legacy module (phase 7).
/// </summary>
public static class DeviceSupport
{
    public const int MinimumIosMajor = 6;

    /// <summary>True only for a known version below the minimum; unknown versions are not judged.</summary>
    public static bool IsBelowMinimum(string? productVersion)
    {
        if (string.IsNullOrEmpty(productVersion))
        {
            return false;
        }

        var dot = productVersion.IndexOf('.', StringComparison.Ordinal);
        var major = dot < 0 ? productVersion : productVersion[..dot];
        return int.TryParse(major, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && value < MinimumIosMajor;
    }
}
