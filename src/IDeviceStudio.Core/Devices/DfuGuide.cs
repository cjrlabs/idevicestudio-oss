using System.Globalization;

namespace IDeviceStudio.Core.Devices;

/// <summary>Hardware buttons a DFU step asks the user to hold.</summary>
[Flags]
public enum DeviceButtons
{
    None = 0,

    /// <summary>Side button (iPhone), top button (iPad), sleep/wake.</summary>
    Power = 1,
    Home = 2,
    VolumeUp = 4,
    VolumeDown = 8,
}

/// <summary>Which button sequence puts a device into DFU.</summary>
public enum DfuLayout
{
    /// <summary>iPhone up to 6s/SE (1st gen), iPod touch, iPads with a Home button.</summary>
    HomeButton,

    /// <summary>iPhone 7/7 Plus: the Home button is not a real button; Volume Down takes its place.</summary>
    VolumeDown,

    /// <summary>iPhone 8 and later (also SE 2nd/3rd gen).</summary>
    SideButton,

    /// <summary>iPads without a Home button: top button plus volume buttons.</summary>
    TopButton,
}

public enum DfuStepId
{
    /// <summary>Power + Home (or Volume Down) until the screen turns black.</summary>
    HoldBoth,

    /// <summary>Release Power, keep Home (or Volume Down) until the app sees DFU.</summary>
    KeepSecond,

    /// <summary>Volume up, volume down, then hold Power until the screen turns black.</summary>
    TapsThenHoldPower,

    /// <summary>Power + Volume Down together.</summary>
    HoldPowerAndVolumeDown,

    /// <summary>Release Power, keep Volume Down until the app sees DFU.</summary>
    KeepVolumeDown,
}

public enum DfuStepEnd
{
    /// <summary>After <see cref="DfuStep.Seconds"/>.</summary>
    Timer,

    /// <summary>When the device disconnects (it restarts: screen black), at the latest after <see cref="DfuStep.Seconds"/>.</summary>
    Disconnect,

    /// <summary>When a DFU device appears; <see cref="DfuStep.Seconds"/> is the give-up time.</summary>
    Dfu,
}

/// <param name="Id">What to do.</param>
/// <param name="Held">Buttons held during the step (for the picture).</param>
/// <param name="Seconds">Duration, or the upper limit for event-driven steps.</param>
/// <param name="EndsOn">What ends the step.</param>
public sealed record DfuStep(DfuStepId Id, DeviceButtons Held, double Seconds, DfuStepEnd EndsOn);

/// <summary>
/// Button sequences for DFU per device generation (Apple's published sequences). The app does not need the
/// timing to be exact: it watches the device and moves on when the device restarts and when DFU appears.
/// </summary>
public static class DfuGuide
{
    /// <summary>
    /// Upper limit for "until the screen turns black". The restart came 11.4 s into the step on an iPhone 8
    /// (taps included), so 12 s was too tight.
    /// </summary>
    public const double UntilBlackSeconds = 20;

    /// <summary>When the device is not visible (no restart to wait for): go on after this.</summary>
    public const double UntilBlackBlindSeconds = 10;

    /// <summary>
    /// How long to keep the last button held before giving up. DFU showed up 7–10 s after the restart
    /// (iPhone 6, iPhone 8); holding longer does no harm.
    /// </summary>
    public const double KeepSeconds = 20;

    /// <summary>Null for unknown or unsupported devices (Watch, Apple TV, Mac …): the user picks the layout.</summary>
    public static DfuLayout? LayoutFor(string? productType)
    {
        if (string.IsNullOrEmpty(productType) || !TryParse(productType, out var family, out var major))
        {
            return null;
        }

        return family switch
        {
            "iPhone" when major <= 8 => DfuLayout.HomeButton,
            "iPhone" when major == 9 => DfuLayout.VolumeDown,
            "iPhone" => DfuLayout.SideButton,
            "iPod" => DfuLayout.HomeButton,

            // iPad8,x is the 2018 iPad Pro (Face ID); iPad11/12 are the last Home button iPads (mini 5, Air 3, iPad 8/9).
            "iPad" when major <= 7 || major is 11 or 12 => DfuLayout.HomeButton,
            "iPad" => DfuLayout.TopButton,
            _ => null,
        };
    }

    public static IReadOnlyList<DfuStep> StepsFor(DfuLayout layout) => layout switch
    {
        DfuLayout.HomeButton =>
        [
            new(DfuStepId.HoldBoth, DeviceButtons.Power | DeviceButtons.Home, UntilBlackSeconds, DfuStepEnd.Disconnect),
            new(DfuStepId.KeepSecond, DeviceButtons.Home, KeepSeconds, DfuStepEnd.Dfu),
        ],
        DfuLayout.VolumeDown =>
        [
            new(DfuStepId.HoldBoth, DeviceButtons.Power | DeviceButtons.VolumeDown, UntilBlackSeconds, DfuStepEnd.Disconnect),
            new(DfuStepId.KeepSecond, DeviceButtons.VolumeDown, KeepSeconds, DfuStepEnd.Dfu),
        ],
        _ =>
        [
            new(DfuStepId.TapsThenHoldPower, DeviceButtons.Power, UntilBlackSeconds, DfuStepEnd.Disconnect),
            new(DfuStepId.HoldPowerAndVolumeDown, DeviceButtons.Power | DeviceButtons.VolumeDown, 5, DfuStepEnd.Timer),
            new(DfuStepId.KeepVolumeDown, DeviceButtons.VolumeDown, KeepSeconds, DfuStepEnd.Dfu),
        ],
    };

    /// <summary>"iPhone10,3" → ("iPhone", 10).</summary>
    private static bool TryParse(string productType, out string family, out int major)
    {
        var i = 0;
        while (i < productType.Length && !char.IsAsciiDigit(productType[i]))
        {
            i++;
        }

        var comma = productType.IndexOf(',', i);
        family = productType[..i];
        major = 0;
        return i > 0 && comma > i && int.TryParse(productType.AsSpan(i, comma - i), NumberStyles.None, CultureInfo.InvariantCulture, out major);
    }
}
