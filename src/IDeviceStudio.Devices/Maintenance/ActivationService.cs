using IDeviceStudio.Core.Maintenance;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Maintenance;

/// <summary>Activation through libideviceactivation (<see cref="DeviceActivator"/>).</summary>
public sealed class ActivationService : IActivationService
{
    public Task<ActivationResult> ActivateAsync(string udid, CancellationToken cancellationToken = default)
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
                    var result = DeviceActivator.Activate(device, lockdown, LockdownProbe.Label);
                    var outcome = result.Outcome switch
                    {
                        DeviceActivationOutcome.Activated => ActivationOutcome.Activated,
                        DeviceActivationOutcome.NeedsInput => ActivationOutcome.NeedsInput,
                        _ => ActivationOutcome.Failed,
                    };
                    return new ActivationResult(outcome, result.Detail);
                }
            },
            cancellationToken);
    }
}
