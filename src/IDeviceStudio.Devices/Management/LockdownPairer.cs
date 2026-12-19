using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Management;

/// <summary>lockdownd_pair on a session-less client; the pair record is stored by usbmuxd.</summary>
internal sealed class LockdownPairer : IDevicePairer
{
    public Task<PairStep> TryPairAsync(string udid, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            try
            {
                using var device = NativeDevice.Open(udid);
                using var lockdown = LockdownClient.ConnectWithoutSession(device, LockdownProbe.Label);
                return lockdown.Pair() switch
                {
                    LockdownError.Success => PairStep.Paired,
                    LockdownError.PairingDialogResponsePending => PairStep.DialogShown,
                    LockdownError.PasswordProtected => PairStep.Locked,
                    LockdownError.UserDeniedPairing => PairStep.Denied,
                    _ => PairStep.Failed,
                };
            }
            catch (Exception ex) when (ex is LockdownException or IDeviceException)
            {
                return PairStep.Failed;
            }
        }, cancellationToken);
}
