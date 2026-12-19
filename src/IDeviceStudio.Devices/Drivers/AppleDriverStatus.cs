using System.Net.Sockets;
using Microsoft.Win32;

namespace IDeviceStudio.Devices.Drivers;

public enum ServiceState
{
    NotInstalled,
    Stopped,
    StartPending,
    StopPending,
    Running,
    ContinuePending,
    PausePending,
    Paused,
    Unknown,
}

/// <summary>Start types as in QUERY_SERVICE_CONFIG.</summary>
public enum ServiceStartType
{
    Boot = 0,
    System = 1,
    Automatic = 2,
    Manual = 3,
    Disabled = 4,
    Unknown = -1,
}

/// <summary>Snapshot of the Apple Mobile Device Support installation.</summary>
public sealed record AppleDriverStatus(
    ServiceState Service,
    ServiceStartType StartType,
    string? AmdsVersion,
    string? AmdsInstallDir,
    bool UsbmuxdReachable,
    IReadOnlyList<string> InstalledProducts)
{
    public const string ServiceName = "Apple Mobile Device Service";
    public const int UsbmuxdPort = 27015;

    /// <summary>Everything libimobiledevice needs is in place.</summary>
    public bool IsReady => Service == ServiceState.Running && UsbmuxdReachable;

    public static async Task<AppleDriverStatus> QueryAsync(CancellationToken cancellationToken = default)
    {
        var (state, startType) = QueryService();
        string? version = null, installDir = null;
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Apple Inc.\Apple Mobile Device Support"))
        {
            version = key?.GetValue("Version") as string;
            installDir = key?.GetValue("InstallDir") as string;
        }

        return new AppleDriverStatus(
            state,
            startType,
            version,
            installDir,
            await IsUsbmuxdReachableAsync(cancellationToken).ConfigureAwait(false),
            FindInstalledAppleProducts());
    }

    private static unsafe (ServiceState, ServiceStartType) QueryService()
    {
        var scm = Win32.OpenSCManager(null, null, Win32.ScManagerConnect);
        if (scm == 0)
        {
            return (ServiceState.Unknown, ServiceStartType.Unknown);
        }

        try
        {
            var service = Win32.OpenService(scm, ServiceName, Win32.ServiceQueryStatus | Win32.ServiceQueryConfig);
            if (service == 0)
            {
                return System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == Win32.ErrorServiceDoesNotExist
                    ? (ServiceState.NotInstalled, ServiceStartType.Unknown)
                    : (ServiceState.Unknown, ServiceStartType.Unknown);
            }

            try
            {
                var state = Win32.QueryServiceStatus(service, out var status)
                    ? status.CurrentState switch
                    {
                        1 => ServiceState.Stopped,
                        2 => ServiceState.StartPending,
                        3 => ServiceState.StopPending,
                        4 => ServiceState.Running,
                        5 => ServiceState.ContinuePending,
                        6 => ServiceState.PausePending,
                        7 => ServiceState.Paused,
                        _ => ServiceState.Unknown,
                    }
                    : ServiceState.Unknown;

                var startType = ServiceStartType.Unknown;
                _ = Win32.QueryServiceConfig(service, null, 0, out var needed);
                if (needed > 0 && needed < 64 * 1024)
                {
                    var buffer = stackalloc byte[(int)needed];
                    if (Win32.QueryServiceConfig(service, buffer, needed, out _))
                    {
                        startType = (ServiceStartType)((Win32.QueryServiceConfigHead*)buffer)->StartType;
                    }
                }

                return (state, startType);
            }
            finally
            {
                Win32.CloseServiceHandle(service);
            }
        }
        finally
        {
            Win32.CloseServiceHandle(scm);
        }
    }

    private static async Task<bool> IsUsbmuxdReachableAsync(CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await client.ConnectAsync(System.Net.IPAddress.Loopback, UsbmuxdPort, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Apple entries from the uninstall registry (iTunes, AMDS, Bonjour …). Store apps are not listed there.</summary>
    private static List<string> FindInstalledAppleProducts()
    {
        var result = new List<string>();
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(path);
            if (root is null)
            {
                continue;
            }

            foreach (var name in root.GetSubKeyNames())
            {
                using var entry = root.OpenSubKey(name);
                if (entry?.GetValue("Publisher") is "Apple Inc." && entry.GetValue("DisplayName") is string displayName)
                {
                    var version = entry.GetValue("DisplayVersion") as string;
                    result.Add(version is null ? displayName : $"{displayName} {version}");
                }
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }
}
