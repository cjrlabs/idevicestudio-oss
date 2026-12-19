using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>An opened connection to a device in Recovery or DFU (libirecovery). Blocking calls.</summary>
public sealed unsafe class RecoveryClient : IDisposable
{
    private readonly RecoverySafeHandle _handle;

    private RecoveryClient(RecoverySafeHandle handle)
    {
        _handle = handle;
    }

    /// <summary>Opens the device with this ECID. Each attempt waits about a second if the device is not there.</summary>
    public static RecoveryClient Open(ulong ecid, int attempts = 3)
    {
        var error = LibIRecovery.irecv_open_with_ecid_and_attempts(out var client, ecid, attempts);
        if (error != RecoveryError.Success)
        {
            if (client != 0)
            {
                _ = LibIRecovery.irecv_close(client);
            }

            throw new RecoveryException(error, "irecv_open_with_ecid");
        }

        return new RecoveryClient(new RecoverySafeHandle(client));
    }

    public RecoveryDeviceInfo ReadInfo()
    {
        var error = LibIRecovery.irecv_get_mode(_handle, out var mode);
        if (error != RecoveryError.Success)
        {
            throw new RecoveryException(error, "irecv_get_mode");
        }

        var info = LibIRecovery.irecv_get_device_info(_handle);
        if (info == null)
        {
            throw new RecoveryException(RecoveryError.UnknownError, "irecv_get_device_info");
        }

        return RecoveryInfoReader.Read(info, mode);
    }

    /// <summary>
    /// Leaves Recovery like <c>irecovery -n</c>: sets auto-boot, saves the NVRAM and reboots. Only in
    /// <see cref="RecoveryMode.Recovery"/>; DFU can only be left by a forced restart on the device.
    /// </summary>
    /// <exception cref="RecoveryException"><see cref="RecoveryError.Unsupported"/> outside Recovery.</exception>
    public void ExitRecovery()
    {
        if (ReadInfo().Mode != RecoveryMode.Recovery)
        {
            throw new RecoveryException(RecoveryError.Unsupported, "exit recovery (device is not in Recovery)");
        }

        Check(LibIRecovery.irecv_setenv(_handle, "auto-boot", "true"), "irecv_setenv(auto-boot)");
        Check(LibIRecovery.irecv_saveenv(_handle), "irecv_saveenv");

        // The device drops off the bus while rebooting; libirecovery may report that as an error.
        var reboot = LibIRecovery.irecv_reboot(_handle);
        if (reboot is not (RecoveryError.Success or RecoveryError.UsbStatus or RecoveryError.Pipe or RecoveryError.NoDevice))
        {
            throw new RecoveryException(reboot, "irecv_reboot");
        }
    }

    public void Dispose() => _handle.Dispose();

    private static void Check(RecoveryError error, string operation)
    {
        if (error != RecoveryError.Success)
        {
            throw new RecoveryException(error, operation);
        }
    }
}
