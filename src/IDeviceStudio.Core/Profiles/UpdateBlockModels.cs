namespace IDeviceStudio.Core.Profiles;

/// <summary>An installed profile that stops iOS update offers (a beta software profile).</summary>
/// <param name="Identifier">PayloadIdentifier, needed for removal.</param>
/// <param name="Name">Display name as shown in Settings.</param>
/// <param name="RemovalDate">iOS removes the profile on its own at this time. GetProfileList on iOS 27 doesn't report it, so it is usually null.</param>
public sealed record UpdateBlockProfileInfo(string Identifier, string Name, DateTimeOffset? RemovalDate);

/// <summary>
/// "Stop iOS updates". Installing the profile from the PC is not possible (iOS requires Apple's signature for the
/// payload and refuses it over MCInstall), so the user installs it on the device; the app
/// shows the state and can remove it.
/// </summary>
public interface IUpdateBlockService
{
    /// <summary>The installed blocking profile, or null when none is installed.</summary>
    Task<UpdateBlockProfileInfo?> GetAsync(string udid, CancellationToken cancellationToken = default);

    Task RemoveAsync(string udid, UpdateBlockProfileInfo profile, CancellationToken cancellationToken = default);
}

/// <summary>Where the guide's QR code and link point to.</summary>
public static class UpdateBlockGuide
{
    /// <summary>
    /// Our page on idevicestudio.com explains the steps and links to the profile's source. The page must never host
    /// Apple's profile itself ("Do not distribute"). The website has an English and a German version.
    /// </summary>
    public static Uri PageFor(System.Globalization.CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.TwoLetterISOLanguageName == "de" ? PageDe : PageEn;
    }

    public static Uri PageEn { get; } = new("https://idevicestudio.com/block-updates/");

    public static Uri PageDe { get; } = new("https://idevicestudio.com/de/updates-stoppen/");
}
