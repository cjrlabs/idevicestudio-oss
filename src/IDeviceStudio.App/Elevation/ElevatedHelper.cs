using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using IDeviceStudio.Devices.Drivers;

namespace IDeviceStudio.App.Elevation;

/// <summary>
/// The only code that runs with admin rights: the app starts its own exe again through UAC with one
/// of these verbs, the helper does exactly that one job and exits with a code. No UI, no host, no
/// network. The main app never runs elevated.
/// </summary>
internal static class ElevatedHelper
{
    public const string InstallDriverVerb = "--elevated-install-driver";
    public const string RepairServiceVerb = "--elevated-repair-service";

    // Our own codes, outside the msiexec / net.exe ranges.
    public const int BadArguments = 0x5E01;
    public const int SignatureRejected = 0x5E02;
    public const int HelperFailed = 0x5E03;

    private static readonly string s_system32 = Environment.SystemDirectory;

    public static bool IsHelperCall(string[] args) => args is [var first, ..] && first.StartsWith("--elevated-", StringComparison.Ordinal);

    public static int Run(string[] args)
    {
        try
        {
            return args switch
            {
                [InstallDriverVerb, var msi, var log] => InstallDriver(msi, log),
                [RepairServiceVerb] => RepairService(),
                _ => BadArguments,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return HelperFailed;
        }
    }

    /// <summary>Builds the argument string for <see cref="InstallDriverVerb"/>. Windows paths can't contain quotes.</summary>
    public static string InstallDriverArguments(string msiPath, string logPath)
        => $"{InstallDriverVerb} \"{msiPath}\" \"{logPath}\"";

    /// <summary>
    /// Copies the MSI into a folder only admins can change, checks Apple's signature on that copy
    /// and installs exactly that copy. The user-writable download can't be swapped in between.
    /// </summary>
    private static int InstallDriver(string msiPath, string logPath)
    {
        if (!File.Exists(msiPath) || !Path.IsPathFullyQualified(logPath))
        {
            return BadArguments;
        }

        var folder = CreateAdminOnlyFolder();
        try
        {
            var copy = Path.Combine(folder, "AppleMobileDeviceSupport64.msi");
            File.Copy(msiPath, copy);
            if (!AuthenticodeVerifier.Verify(copy).IsSignedByApple)
            {
                return SignatureRejected;
            }

            return RunAndWait(Path.Combine(s_system32, "msiexec.exe"), "/i", copy, "/qn", "/norestart", "/l*v", logPath);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Automatic start, then stop and start again (also fixes a running but unresponsive service).</summary>
    private static int RepairService()
    {
        var sc = Path.Combine(s_system32, "sc.exe");
        var net = Path.Combine(s_system32, "net.exe");
        _ = RunAndWait(sc, "config", AppleDriverStatus.ServiceName, "start=", "auto");
        _ = RunAndWait(net, "stop", AppleDriverStatus.ServiceName);
        return RunAndWait(net, "start", AppleDriverStatus.ServiceName);
    }

    /// <summary>
    /// A fresh folder under %SystemRoot%\Temp: users may create items there but not rename or delete
    /// ours, and the folder itself grants access to SYSTEM and Administrators only.
    /// </summary>
    private static string CreateAdminOnlyFolder()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "iDeviceStudio-" + Guid.NewGuid().ToString("N"));
        security.CreateDirectory(path);
        return path;
    }

    private static int RunAndWait(string fileName, params string[] arguments)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Process did not start.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
