using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>
/// com.apple.syslog_relay: the device log as a byte stream (lines end with '\n', NUL bytes in
/// between are padding). Read it with <see cref="Receive"/> from one thread.
/// </summary>
public sealed unsafe class SyslogRelayClient : IDisposable
{
    private readonly SyslogRelaySafeHandle _handle;

    private SyslogRelayClient(SyslogRelaySafeHandle handle)
    {
        _handle = handle;
    }

    public const string ServiceName = "com.apple.syslog_relay";

    /// <summary>
    /// Starts the service through <paramref name="lockdown"/> (needs a trusted session). Going through our own
    /// lockdown call keeps the real reason on failure (e.g. <see cref="LockdownError.PasswordProtected"/> right
    /// after a restart); syslog_relay_client_start_service reduces it to a generic error.
    /// </summary>
    public static SyslogRelayClient Start(NativeDevice device, LockdownClient lockdown)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(ServiceName);
        var error = LibIMobileDevice.syslog_relay_client_new(device.Handle, service, out var client);
        if (error != SyslogRelayError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.syslog_relay_client_free(client);
            }

            throw new SyslogRelayException(error, "syslog_relay_client_new");
        }

        return new SyslogRelayClient(new SyslogRelaySafeHandle(client, device.Handle));
    }

    /// <summary>
    /// Fills <paramref name="buffer"/> with what arrived within <paramref name="timeoutMs"/>.
    /// Returns 0 when nothing came; throws when the connection is gone.
    /// </summary>
    public int Receive(Span<byte> buffer, uint timeoutMs)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        uint received;
        SyslogRelayError error;
        fixed (byte* p = buffer)
        {
            error = LibIMobileDevice.syslog_relay_receive_with_timeout(_handle, p, (uint)buffer.Length, out received, timeoutMs);
        }

        if (error is SyslogRelayError.Success or SyslogRelayError.Timeout or SyslogRelayError.NotEnoughData)
        {
            return (int)received;
        }

        throw new SyslogRelayException(error, "syslog_relay_receive_with_timeout");
    }

    public void Dispose() => _handle.Dispose();
}
