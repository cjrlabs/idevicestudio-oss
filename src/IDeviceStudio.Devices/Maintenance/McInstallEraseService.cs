using IDeviceStudio.Core.Maintenance;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Maintenance;

/// <summary>
/// Erase via com.apple.mobile.MCInstall "EraseDevice", then a restart via diagnostics_relay: on iPhone XR (iOS 18,
/// unsupervised) the device marks the erase and runs it only after a restart.
/// </summary>
public sealed class McInstallEraseService : IEraseService
{
    public Task<bool> EraseAsync(string udid, CancellationToken cancellationToken = default)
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
                    using (var client = McInstallClient.Start(device, lockdown))
                    {
                        // No HelloHostIdentifier first: the device then ignores EraseDevice.
                        client.EraseDevice(preserveDataPlan: true, disallowProximitySetup: false);
                    }

                    // iOS 18 (unsupervised) only shows "Resetting iPhone" and wipes on the next start.
                    Thread.Sleep(TimeSpan.FromSeconds(3));
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var diagnostics = DiagnosticsRelayClient.Start(device, lockdown);
                        diagnostics.Restart();
                        return true;
                    }
                    catch (Exception ex) when (ex is DiagnosticsRelayException or ServiceException or LockdownException)
                    {
                        return false;
                    }
                }
            },
            cancellationToken);
    }
}
