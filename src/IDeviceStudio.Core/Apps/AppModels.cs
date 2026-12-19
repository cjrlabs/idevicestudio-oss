namespace IDeviceStudio.Core.Apps;

/// <summary>An installed user app.</summary>
/// <param name="BundleId">e.g. com.example.app.</param>
/// <param name="Name">Display name on the home screen.</param>
/// <param name="Version">CFBundleShortVersionString.</param>
/// <param name="AppSize">StaticDiskUsage: the app itself.</param>
/// <param name="DataSize">DynamicDiskUsage: documents and data.</param>
/// <param name="SharesFiles">UIFileSharingEnabled: files reachable via house_arrest.</param>
public sealed record InstalledApp(string BundleId, string Name, string? Version, long? AppSize, long? DataSize, bool SharesFiles)
{
    public long? TotalSize => AppSize is null && DataSize is null ? null : (AppSize ?? 0) + (DataSize ?? 0);
}

/// <summary>
/// A home screen icon without an installed app behind it: an install that got stuck (placeholder, "invalid icon").
/// </summary>
/// <param name="Identifier">The icon's display identifier; installation_proxy removes it by this ID.</param>
/// <param name="Name">Name under the icon.</param>
public sealed record StuckInstall(string Identifier, string Name);

/// <summary>Progress of an IPA install: upload, then the device installs.</summary>
public enum AppInstallPhase
{
    Uploading,
    Installing,
}

public sealed record AppInstallProgress(AppInstallPhase Phase, double? Fraction);

/// <summary>installation_proxy and springboard services. Trusted devices only.</summary>
public interface IAppService
{
    Task<IReadOnlyList<InstalledApp>> ListAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>PNG icons by bundle ID; apps without an icon are missing from the result.</summary>
    Task<IReadOnlyDictionary<string, byte[]>> GetIconsAsync(string udid, IReadOnlyCollection<string> bundleIds, CancellationToken cancellationToken = default);

    /// <summary>Home screen icons that installation_proxy does not know (any type), web clips excluded.</summary>
    Task<IReadOnlyList<StuckInstall>> FindStuckInstallsAsync(string udid, CancellationToken cancellationToken = default);

    /// <summary>Removes the app and its data from the device. Also removes stuck installs by their identifier.</summary>
    Task UninstallAsync(string udid, string bundleId, CancellationToken cancellationToken = default);

    /// <summary>Uploads the IPA to PublicStaging and installs it. The device checks the signature.</summary>
    Task InstallAsync(string udid, string ipaPath, IProgress<AppInstallProgress>? progress, CancellationToken cancellationToken = default);
}
