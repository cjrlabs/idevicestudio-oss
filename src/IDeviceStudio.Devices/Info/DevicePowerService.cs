using IDeviceStudio.Core.Devices;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Info;

/// <summary>
/// Restart and shutdown via diagnostics_relay, entering Recovery via lockdown (all need pairing),
/// leaving Recovery via libirecovery.
/// </summary>
public sealed class DevicePowerService : IDevicePowerService
{
    public Task RestartAsync(string udid, CancellationToken cancellationToken = default)
        => RunDiagnosticsAsync(udid, static client => client.Restart(), cancellationToken);

    public Task ShutdownAsync(string udid, CancellationToken cancellationToken = default)
        => RunDiagnosticsAsync(udid, static client => client.Shutdown(), cancellationToken);

    public Task<ulong?> EnterRecoveryAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                using var lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                ulong? ecid = lockdown.GetValue(key: "UniqueChipID") is PlistInteger id && id.Value > 0 && id.Value <= ulong.MaxValue
                    ? (ulong)id.Value
                    : null;
                lockdown.EnterRecovery();
                return ecid;
            },
            cancellationToken);
    }

    public Task ExitRecoveryAsync(ulong ecid, CancellationToken cancellationToken = default)
        => Task.Run(
            () =>
            {
                using var client = RecoveryClient.Open(ecid);
                client.ExitRecovery();
            },
            cancellationToken);

    private static Task RunDiagnosticsAsync(string udid, Action<DiagnosticsRelayClient> action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                // WaitForDisconnect: the device acts when this client is disposed at the end of the block.
                using var client = DiagnosticsRelayClient.Start(device, LockdownProbe.Label);
                action(client);
            },
            cancellationToken);
    }
}
