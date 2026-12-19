namespace IDeviceStudio.App;

/// <summary>
/// Well-known folders under LocalAppData. Paths handed to the native tools should stay
/// ASCII-safe (MINGW64/msvcrt uses the ANSI code page).
/// </summary>
internal static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iDeviceStudio");

    public static string LogDirectory { get; } = Path.Combine(DataDirectory, "logs");

    /// <summary>Default for downloaded IPSW files (setting: firmware folder).</summary>
    public static string FirmwareDirectory { get; } = Path.Combine(DataDirectory, "Firmware");

    /// <summary>Default for device backups (setting: backup folder).</summary>
    public static string BackupDirectory { get; } = Path.Combine(DataDirectory, "Backups");
}
