using IDeviceStudio.Native.Interop;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Native;

/// <summary>
/// com.apple.mobile.diagnostics_relay: IORegistry queries (battery …). Needs a trusted device.
/// MobileGestalt is deliberately not exposed: it answers "deprecated" for most keys on iOS 17+.
/// </summary>
public sealed class DiagnosticsRelayClient : IDisposable
{
    private readonly DiagnosticsRelaySafeHandle _handle;

    private DiagnosticsRelayClient(DiagnosticsRelaySafeHandle handle)
    {
        _handle = handle;
    }

    public const string ServiceName = "com.apple.mobile.diagnostics_relay";

    /// <summary>
    /// Starts the service through its own lockdown session. Lockdown errors pass through as
    /// <see cref="LockdownException"/> (e.g. <see cref="LockdownError.PasswordProtected"/> before the first unlock
    /// after a restart); diagnostics_relay_client_start_service would reduce them to UnknownError.
    /// </summary>
    public static DiagnosticsRelayClient Start(NativeDevice device, string label)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrEmpty(label);

        using var lockdown = LockdownClient.Connect(device, label);
        return Start(device, lockdown);
    }

    public static DiagnosticsRelayClient Start(NativeDevice device, LockdownClient lockdown)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(ServiceName);
        var error = LibIMobileDevice.diagnostics_relay_client_new(device.Handle, service, out var client);
        if (error != DiagnosticsRelayError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.diagnostics_relay_client_free(client);
            }

            throw new DiagnosticsRelayException(error, "diagnostics_relay_client_new");
        }

        return new DiagnosticsRelayClient(new DiagnosticsRelaySafeHandle(client, device.Handle));
    }

    /// <summary>
    /// Properties of one IORegistry entry, found by name and/or class (e.g. class IOPMPowerSource).
    /// Returns null when the device has no such entry.
    /// </summary>
    public PlistDict? QueryIORegistryEntry(string? name, string? className)
    {
        var error = LibIMobileDevice.diagnostics_relay_query_ioregistry_entry(_handle, name, className, out var result);
        using (result)
        {
            if (error != DiagnosticsRelayError.Success)
            {
                throw new DiagnosticsRelayException(error, $"diagnostics_relay_query_ioregistry_entry({name ?? "-"}, {className ?? "-"})");
            }

            // The library returns the "Diagnostics" dict; the entry itself sits under "IORegistry".
            return result.IsInvalid ? null : (PlistReader.Read(result) as PlistDict)?["IORegistry"] as PlistDict;
        }
    }

    /// <summary>
    /// Diagnostics of one category ("All", "WiFi", "GasGauge", "NAND"). Returns the dict under
    /// "Diagnostics" or null; what is inside depends heavily on the iOS version.
    /// </summary>
    public PlistDict? RequestDiagnostics(string type)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        var error = LibIMobileDevice.diagnostics_relay_request_diagnostics(_handle, type, out var result);
        using (result)
        {
            if (error != DiagnosticsRelayError.Success)
            {
                throw new DiagnosticsRelayException(error, $"diagnostics_relay_request_diagnostics({type})");
            }

            return result.IsInvalid ? null : PlistReader.Read(result) as PlistDict;
        }
    }

    /// <summary>
    /// MobileGestalt values for <paramref name="keys"/>. iOS 17+ answers "MobileGestaltDeprecated"
    /// for most keys, so every value is optional.
    /// </summary>
    public PlistDict? QueryMobileGestalt(IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var array = LibPlist.plist_new_array();
        try
        {
            foreach (var key in keys)
            {
                LibPlist.plist_array_append_item(array, LibPlist.plist_new_string(key));
            }

            var error = LibIMobileDevice.diagnostics_relay_query_mobilegestalt(_handle, array, out var result);
            using (result)
            {
                if (error != DiagnosticsRelayError.Success)
                {
                    throw new DiagnosticsRelayException(error, "diagnostics_relay_query_mobilegestalt");
                }

                return result.IsInvalid ? null : PlistReader.Read(result) as PlistDict;
            }
        }
        finally
        {
            LibPlist.plist_free(array);
        }
    }

    /// <summary>Restarts the device once this client is disposed.</summary>
    public void Restart() => Check(LibIMobileDevice.diagnostics_relay_restart(_handle, DiagnosticsRelayAction.WaitForDisconnect), "diagnostics_relay_restart");

    /// <summary>Shuts the device down once this client is disposed.</summary>
    public void Shutdown() => Check(LibIMobileDevice.diagnostics_relay_shutdown(_handle, DiagnosticsRelayAction.WaitForDisconnect), "diagnostics_relay_shutdown");

    public void Dispose() => _handle.Dispose();

    private static void Check(DiagnosticsRelayError error, string operation)
    {
        if (error != DiagnosticsRelayError.Success)
        {
            throw new DiagnosticsRelayException(error, operation);
        }
    }
}
