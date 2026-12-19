using IDeviceStudio.Core.Backup;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Backup;

/// <summary>Reads Status.plist and Manifest.plist of an mobilebackup2 folder (never Info.plist: IMEI, serial).</summary>
public sealed class BackupCatalog : IBackupCatalog
{
    public Task<BackupInfo?> FindAsync(string directory, string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(() => Find(Path.Combine(directory, udid), cancellationToken), cancellationToken);
    }

    internal static BackupInfo? Find(string path, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return null;
        }

        var statusPath = Path.Combine(path, "Status.plist");
        var status = TryRead(statusPath);
        var manifest = TryRead(Path.Combine(path, "Manifest.plist"));
        DateTimeOffset? last = status?.GetString("SnapshotState") == "finished" && status["Date"] is PlistDate date
            ? Browse.BackupBrowser.PlausibleDate(date.Value, statusPath)
            : null;

        long size = 0;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            size += file.Length;
        }

        return new BackupInfo(path, last, size, manifest?.GetBoolean("IsEncrypted"));
    }

    private static PlistDict? TryRead(string file)
    {
        try
        {
            return File.Exists(file) ? PlistParser.Parse(File.ReadAllBytes(file)) as PlistDict : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
