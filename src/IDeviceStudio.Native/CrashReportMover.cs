using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>
/// com.apple.crashreportmover: moves pending crash reports into the folder served by
/// com.apple.crashreportcopymobile and answers "ping" when done.
/// </summary>
public static unsafe class CrashReportMover
{
    public const string CopyServiceName = "com.apple.crashreportcopymobile";

    private const string MoverServiceName = "com.apple.crashreportmover";

    /// <summary>Returns true when the device confirmed the move within <paramref name="timeout"/>.</summary>
    public static bool Move(NativeDevice device, LockdownClient lockdown, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(MoverServiceName);
        var error = LibIMobileDevice.service_client_new(device.Handle, service, out var raw);
        if (error != ServiceError.Success)
        {
            if (raw != 0)
            {
                _ = LibIMobileDevice.service_client_free(raw);
            }

            throw new ServiceException(error, "service_client_new(crashreportmover)");
        }

        using var client = new ServiceClientSafeHandle(raw, device.Handle);
        var received = new byte[4];
        var count = 0;
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (count < received.Length && Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint got;
            fixed (byte* p = &received[count])
            {
                error = LibIMobileDevice.service_receive_with_timeout(client, p, (uint)(received.Length - count), out got, 500);
            }

            if (error is not (ServiceError.Success or ServiceError.Timeout))
            {
                throw new ServiceException(error, "service_receive_with_timeout(crashreportmover)");
            }

            count += (int)got;
        }

        return count == received.Length && received.AsSpan().SequenceEqual("ping"u8);
    }
}
