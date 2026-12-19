using IDeviceStudio.Core.Devices;
using IDeviceStudio.Native;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Management;

/// <summary>Queries lockdownd: with session if trusted, otherwise the public values only.</summary>
internal sealed class LockdownProbe : IDeviceProbe
{
    internal const string Label = "IDeviceStudio";

    // Right after attach, lockdownd often is not ready yet (mux/timeout errors). These are retried.
    private static readonly TimeSpan[] s_retryDelays =
        [TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(3)];

    private readonly TimeProvider _time;

    public LockdownProbe(TimeProvider time)
    {
        _time = time;
    }

    public async Task<ProbeResult> ProbeAsync(string udid, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var lastAttempt = attempt >= s_retryDelays.Length;
                return await Task.Run(() => Probe(udid, lastAttempt), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < s_retryDelays.Length)
            {
                await Task.Delay(s_retryDelays[attempt], _time, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is LockdownException or IDeviceException)
            {
                return new ProbeResult(DeviceState.Error, Error: ex.Message);
            }
        }
    }

    internal static DeviceState MapPairingError(LockdownError error) => error switch
    {
        LockdownError.PasswordProtected => DeviceState.Locked,
        LockdownError.PairingDialogResponsePending => DeviceState.WaitingForTrust,
        LockdownError.UserDeniedPairing => DeviceState.PairingDenied,
        _ => DeviceState.NotPaired,
    };

    /// <summary>One cheap query without handshake: during a restore, the handshake would only fail after retries.</summary>
    private static bool IsInRestoreMode(NativeDevice device)
    {
        try
        {
            using var plain = LockdownClient.ConnectWithoutSession(device, Label);
            return plain.QueryType() == RestoredType;
        }
        catch (LockdownException)
        {
            return false;
        }
    }

    private static bool IsTransient(Exception ex) => ex switch
    {
        LockdownException l => l.Error is LockdownError.MuxError or LockdownError.ReceiveTimeout
            or LockdownError.SslError or LockdownError.InvalidResponse or LockdownError.UnknownError
            or LockdownError.InvalidHostId,
        IDeviceException d => d.Error is IDeviceError.ConnectionRefused or IDeviceError.Timeout or IDeviceError.SslError,
        _ => false,
    };

    internal const string RestoredType = "com.apple.mobile.restored";

    private static ProbeResult Probe(string udid, bool lastAttempt)
    {
        using var device = NativeDevice.Open(udid);
        if (IsInRestoreMode(device))
        {
            return new ProbeResult(DeviceState.Restoring);
        }

        DeviceState state;
        LockdownClient lockdown;
        try
        {
            lockdown = LockdownClient.Connect(device, Label);
            state = DeviceState.Ready;
        }
        catch (LockdownException ex) when (ex.Error.IsPairingProblem()
            // Right after a reboot (seen on iPad mini 4, iPadOS 15, leaving Recovery) lockdown briefly
            // rejects a valid pairing with InvalidHostId. Retry before calling the device untrusted.
            && (ex.Error != LockdownError.InvalidHostId || lastAttempt))
        {
            state = MapPairingError(ex.Error);
            lockdown = LockdownClient.ConnectWithoutSession(device, Label);
        }

        using (lockdown)
        {
            // The global domain without key: one round trip; without session it holds the public keys only.
            var values = lockdown.GetValue() as PlistDict;
            return new ProbeResult(
                state,
                ProductType: values?.GetString("ProductType"),
                ProductVersion: values?.GetString("ProductVersion"),
                BuildVersion: values?.GetString("BuildVersion"),
                DeviceName: values?.GetString("DeviceName"),
                DeviceClass: values?.GetString("DeviceClass"),
                HardwareModel: values?.GetString("HardwareModel"));
        }
    }
}
