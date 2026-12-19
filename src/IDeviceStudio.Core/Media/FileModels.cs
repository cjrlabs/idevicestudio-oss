namespace IDeviceStudio.Core.Media;

/// <summary>An entry in a device folder.</summary>
/// <param name="Name">File or folder name.</param>
/// <param name="Path">Full AFC path.</param>
/// <param name="IsDirectory">Folder.</param>
/// <param name="Size">Bytes (files).</param>
/// <param name="Modified">Last change on the device.</param>
public sealed record DeviceFileEntry(string Name, string Path, bool IsDirectory, long Size, DateTimeOffset? Modified);

/// <summary>One AFC connection: the media area or one app's Documents. Operations run one after another.</summary>
public interface IFileSession : IDisposable
{
    /// <summary>"" for the media area, "/Documents" for app documents.</summary>
    string Root { get; }

    Task<IReadOnlyList<DeviceFileEntry>> ListAsync(string path, CancellationToken cancellationToken = default);

    Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken = default);

    /// <param name="source">Read to the end.</param>
    /// <param name="path">Target file on the device (created or replaced).</param>
    /// <param name="written">Bytes written so far.</param>
    /// <param name="cancellationToken">Checked between chunks.</param>
    Task UploadAsync(Stream source, string path, Action<long>? written = null, CancellationToken cancellationToken = default);

    Task MakeDirectoryAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file or a folder with its contents.</summary>
    Task DeleteAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Files on the device via AFC. Trusted devices only.</summary>
public interface IFileService
{
    /// <param name="udid">Device.</param>
    /// <param name="bundleId">null: the media area (/var/mobile/Media); otherwise that app's Documents (file sharing).</param>
    /// <param name="cancellationToken">Stops opening.</param>
    Task<IFileSession> OpenAsync(string udid, string? bundleId, CancellationToken cancellationToken = default);
}
