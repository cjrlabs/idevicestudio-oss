using IDeviceStudio.Core.Profiles;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Profiles;

/// <summary>Finds and removes a beta software profile via com.apple.mobile.MCInstall.</summary>
public sealed class McInstallUpdateBlockService : IUpdateBlockService
{
    public Task<UpdateBlockProfileInfo?> GetAsync(string udid, CancellationToken cancellationToken = default)
        => RunAsync(
            udid,
            client =>
            {
                var profile = client.GetProfileList().FirstOrDefault(p => IsUpdateBlock(p.Identifier));
                return profile is null ? null : new UpdateBlockProfileInfo(profile.Identifier, profile.DisplayName ?? profile.Identifier, profile.RemovalDate);
            },
            cancellationToken);

    public Task RemoveAsync(string udid, UpdateBlockProfileInfo profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return RunAsync<object?>(
            udid,
            client =>
            {
                var installed = client.GetProfileList().FirstOrDefault(p => p.Identifier == profile.Identifier)
                    ?? throw new InvalidOperationException("The profile is no longer installed.");
                client.RemoveProfile(installed);
                return null;
            },
            cancellationToken);
    }

    /// <summary>
    /// Apple's beta software profiles (iOS, iPadOS, tvOS, …: com.apple.&lt;os&gt;.developersoftware, …seed…) redirect the
    /// software update servers. Other profiles (VPN, MDM, …) are never touched.
    /// </summary>
    internal static bool IsUpdateBlock(string identifier)
        => identifier.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase)
            && (identifier.Contains("developersoftware", StringComparison.OrdinalIgnoreCase)
                || identifier.Contains("betasoftware", StringComparison.OrdinalIgnoreCase)
                || identifier.Contains(".seed", StringComparison.OrdinalIgnoreCase));

    private static Task<T> RunAsync<T>(string udid, Func<McInstallClient, T> action, CancellationToken cancellationToken)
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
                using (var client = McInstallClient.Start(device, lockdown))
                {
                    client.Hello();
                    return action(client);
                }
            },
            cancellationToken);
    }
}
