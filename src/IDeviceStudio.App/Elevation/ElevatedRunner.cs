using System.ComponentModel;
using System.Diagnostics;

namespace IDeviceStudio.App.Elevation;

/// <summary>Starts <see cref="ElevatedHelper"/> through UAC and waits for it.</summary>
internal static class ElevatedRunner
{
    private const int ErrorCancelled = 1223;

    /// <returns>The helper's exit code, or null when the user declined the UAC prompt.</returns>
    public static async Task<int?> RunHelperAsync(string arguments, CancellationToken cancellationToken = default)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown process path.");
        var start = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return null;
        }

        using (process ?? throw new InvalidOperationException("Helper did not start."))
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
    }
}
