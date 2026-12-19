using IDeviceStudio.Native.Interop;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Native;

/// <summary>A lockdownd connection to a device.</summary>
public sealed class LockdownClient : IDisposable
{
    private readonly LockdownSafeHandle _handle;

    private LockdownClient(LockdownSafeHandle handle, bool hasSession)
    {
        _handle = handle;
        HasSession = hasSession;
    }

    /// <summary>
    /// True when the client completed the pairing handshake (device trusts this computer).
    /// Without a session only a small set of public values is readable.
    /// </summary>
    public bool HasSession { get; }

    internal LockdownSafeHandle Handle => _handle;

    /// <summary>Connects with pairing handshake. Fails with a pairing error if the device is not trusted.</summary>
    public static LockdownClient Connect(NativeDevice device, string label)
        => Create(device, label, handshake: true);

    /// <summary>Connects without handshake. Works on untrusted devices; most values are hidden.</summary>
    public static LockdownClient ConnectWithoutSession(NativeDevice device, string label)
        => Create(device, label, handshake: false);

    /// <summary>"com.apple.mobile.lockdown" normally, "com.apple.mobile.restored" while a restore runs.</summary>
    public string? QueryType()
    {
        var error = LibIMobileDevice.lockdownd_query_type(_handle, out var type);
        try
        {
            return error == LockdownError.Success ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8(type) : null;
        }
        finally
        {
            if (type != 0)
            {
                LibPlist.plist_mem_free(type);
            }
        }
    }

    /// <summary>
    /// Reads a value. <paramref name="key"/> = null returns the whole domain as a dictionary.
    /// Returns null when the device does not have the value.
    /// </summary>
    public PlistValue? GetValue(string? domain = null, string? key = null)
    {
        var error = LibIMobileDevice.lockdownd_get_value(_handle, domain, key, out var value);
        using (value)
        {
            if (error is LockdownError.MissingValue or LockdownError.MissingKey)
            {
                return null;
            }

            if (error != LockdownError.Success)
            {
                throw new LockdownException(error, $"lockdownd_get_value({domain ?? "<global>"}, {key ?? "<all>"})");
            }

            return value.IsInvalid ? null : PlistReader.Read(value);
        }
    }

    /// <summary>
    /// Asks the device to trust this computer (shows "Trust This Computer?"). Expected results are
    /// returned, not thrown: <see cref="LockdownError.PairingDialogResponsePending"/> while the dialog
    /// is open, <see cref="LockdownError.PasswordProtected"/> while locked,
    /// <see cref="LockdownError.UserDeniedPairing"/>, or <see cref="LockdownError.Success"/>.
    /// Use a client from <see cref="ConnectWithoutSession"/>.
    /// </summary>
    public LockdownError Pair() => LibIMobileDevice.lockdownd_pair(_handle, 0);

    /// <summary>
    /// Reboots the device into Recovery. Nothing is erased; the device stays in Recovery until it is
    /// told to boot normally again (<see cref="RecoveryClient.ExitRecovery"/>).
    /// </summary>
    public void EnterRecovery()
    {
        var error = LibIMobileDevice.lockdownd_enter_recovery(_handle);
        if (error != LockdownError.Success)
        {
            throw new LockdownException(error, "lockdownd_enter_recovery");
        }
    }

    /// <summary>Starts a lockdown service (needs a session). The caller owns the descriptor.</summary>
    internal ServiceDescriptorSafeHandle StartService(string identifier)
    {
        var error = LibIMobileDevice.lockdownd_start_service(_handle, identifier, out var service);
        if (error != LockdownError.Success)
        {
            service.Dispose();
            throw new LockdownException(error, $"lockdownd_start_service({identifier})");
        }

        return service;
    }

    /// <summary>Whether lockdown starts the service (the connection is closed right away).</summary>
    public bool CanStartService(string identifier)
    {
        var error = LibIMobileDevice.lockdownd_start_service(_handle, identifier, out var service);
        service.Dispose();
        return error == LockdownError.Success;
    }

    public void Dispose() => _handle.Dispose();

    private static LockdownClient Create(NativeDevice device, string label, bool handshake)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrEmpty(label);

        var error = handshake
            ? LibIMobileDevice.lockdownd_client_new_with_handshake(device.Handle, out var client, label)
            : LibIMobileDevice.lockdownd_client_new(device.Handle, out client, label);

        if (error != LockdownError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.lockdownd_client_free(client);
            }

            throw new LockdownException(error, handshake ? "lockdownd_client_new_with_handshake" : "lockdownd_client_new");
        }

        return new LockdownClient(new LockdownSafeHandle(client, device.Handle), handshake);
    }
}
