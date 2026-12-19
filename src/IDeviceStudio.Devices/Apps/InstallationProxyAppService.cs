using IDeviceStudio.Core.Apps;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Apps;

/// <summary>Apps via installation_proxy, icons via springboardservices, IPA upload via AFC (PublicStaging).</summary>
public sealed class InstallationProxyAppService : IAppService
{
    internal const string StagingDirectory = "PublicStaging";

    /// <summary>Sizes only come when asked for explicitly (iPadOS 26).</summary>
    internal static readonly string[] Attributes =
    [
        "CFBundleIdentifier", "CFBundleDisplayName", "CFBundleName", "CFBundleShortVersionString",
        "StaticDiskUsage", "DynamicDiskUsage", "UIFileSharingEnabled",
    ];

    public Task<IReadOnlyList<InstalledApp>> ListAsync(string udid, CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<InstalledApp>>(
            udid,
            (device, lockdown) =>
            {
                using var proxy = InstallationProxyClient.Start(device, lockdown);
                return [.. proxy.Browse("User", Attributes).Select(Map).OfType<InstalledApp>()
                    .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
            },
            cancellationToken);

    public Task<IReadOnlyList<StuckInstall>> FindStuckInstallsAsync(string udid, CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<StuckInstall>>(
            udid,
            (device, lockdown) =>
            {
                HashSet<string> installed;
                using (var proxy = InstallationProxyClient.Start(device, lockdown))
                {
                    installed = [.. proxy.Browse("Any", ["CFBundleIdentifier"]).Select(a => a.GetString("CFBundleIdentifier")).OfType<string>()];
                }

                using var springboard = SpringBoardClient.Start(device, lockdown);
                return springboard.GetIconState() is { } state ? FindStuck(state, installed) : [];
            },
            cancellationToken);

    /// <summary>
    /// Icons whose identifier installation_proxy does not list. Verified on iPadOS 26: a failed IPA install leaves an
    /// icon with displayIdentifier but no bundleIdentifier; uninstalling that identifier removes it.
    /// </summary>
    internal static List<StuckInstall> FindStuck(PlistArray state, IReadOnlySet<string> installed)
    {
        var stuck = new List<StuckInstall>();
        void Walk(PlistValue value)
        {
            switch (value)
            {
                case PlistArray array:
                    foreach (var item in array.Items)
                    {
                        Walk(item);
                    }

                    break;
                case PlistDict folder when folder["iconLists"] is PlistArray lists:
                    Walk(lists);
                    break;
                case PlistDict icon:
                    var id = icon.GetString("bundleIdentifier") ?? icon.GetString("displayIdentifier");
                    if (id is { Length: > 0 } && !installed.Contains(id) && !IsWebClip(icon, id) && stuck.TrueForAll(s => s.Identifier != id))
                    {
                        stuck.Add(new StuckInstall(id, icon.GetString("displayName") ?? id));
                    }

                    break;
            }
        }

        Walk(state);
        return stuck;
    }

    private static bool IsWebClip(PlistDict icon, string id)
        => id.StartsWith("com.apple.webapp", StringComparison.Ordinal) || icon["webClipURL"] is not null;

    public Task<IReadOnlyDictionary<string, byte[]>> GetIconsAsync(string udid, IReadOnlyCollection<string> bundleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundleIds);
        return RunAsync<IReadOnlyDictionary<string, byte[]>>(
            udid,
            (device, lockdown) =>
            {
                using var springboard = SpringBoardClient.Start(device, lockdown);
                var icons = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (var id in bundleIds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (springboard.GetIconPng(id) is { } png)
                        {
                            icons[id] = png;
                        }
                    }
                    catch (SbServicesException)
                    {
                        // One missing icon must not cost the others.
                    }
                }

                return icons;
            },
            cancellationToken);
    }

    public Task UninstallAsync(string udid, string bundleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(bundleId);
        return RunAsync(
            udid,
            (device, lockdown) =>
            {
                using var proxy = InstallationProxyClient.Start(device, lockdown);
                proxy.Uninstall(bundleId);
                return true;
            },
            cancellationToken);
    }

    public Task InstallAsync(string udid, string ipaPath, IProgress<AppInstallProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(ipaPath);
        return RunAsync(
            udid,
            (device, lockdown) =>
            {
                var remote = $"{StagingDirectory}/{Guid.NewGuid():N}.ipa";
                using (var afc = AfcClient.Start(device, lockdown, AfcClient.MediaServiceName))
                {
                    afc.MakeDirectory(StagingDirectory);
                    using var input = File.OpenRead(ipaPath);
                    progress?.Report(new AppInstallProgress(AppInstallPhase.Uploading, 0));
                    afc.Upload(input, remote, written => progress?.Report(new AppInstallProgress(AppInstallPhase.Uploading, input.Length > 0 ? (double)written / input.Length : null)), cancellationToken);
                }

                progress?.Report(new AppInstallProgress(AppInstallPhase.Installing, null));
                using var proxy = InstallationProxyClient.Start(device, lockdown);
                try
                {
                    proxy.Install(remote, percent => progress?.Report(new AppInstallProgress(AppInstallPhase.Installing, percent / 100.0)), TimeSpan.FromMinutes(15));
                }
                finally
                {
                    // The device usually removes the package itself; make sure it does not stay on failure.
                    try
                    {
                        using var afc = AfcClient.Start(device, lockdown, AfcClient.MediaServiceName);
                        afc.Remove(remote);
                    }
                    catch (Exception ex) when (ex is AfcException or LockdownException)
                    {
                    }
                }

                return true;
            },
            cancellationToken);
    }

    internal static InstalledApp? Map(PlistDict app)
    {
        if (app.GetString("CFBundleIdentifier") is not { Length: > 0 } id)
        {
            return null;
        }

        var name = app.GetString("CFBundleDisplayName") is { Length: > 0 } display ? display : app.GetString("CFBundleName") ?? id;
        return new InstalledApp(id, name, app.GetString("CFBundleShortVersionString"), app.GetInt64("StaticDiskUsage"), app.GetInt64("DynamicDiskUsage"), app.GetBoolean("UIFileSharingEnabled") == true);
    }

    private static Task<T> RunAsync<T>(string udid, Func<NativeDevice, LockdownClient, T> action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                LockdownClient lockdown;
                try
                {
                    lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                }
                catch (LockdownException ex) when (ex.Error.IsPairingProblem())
                {
                    throw new InvalidOperationException("The device does not trust this computer.", ex);
                }

                using (lockdown)
                {
                    return action(device, lockdown);
                }
            },
            cancellationToken);
    }
}
