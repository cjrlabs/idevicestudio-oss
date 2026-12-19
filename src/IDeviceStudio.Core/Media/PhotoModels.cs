namespace IDeviceStudio.Core.Media;

public enum MediaKind
{
    Photo,
    Video,
}

/// <summary>A photo or video in the device's camera roll (DCIM).</summary>
/// <param name="Path">AFC path, e.g. DCIM/100APPLE/IMG_0001.HEIC.</param>
/// <param name="Name">File name.</param>
/// <param name="Size">Bytes.</param>
/// <param name="Modified">Taken/changed, as the file system reports it.</param>
/// <param name="Kind">Photo or video.</param>
public sealed record DevicePhoto(string Path, string Name, long Size, DateTimeOffset? Modified, MediaKind Kind);

/// <param name="Items">Newest first.</param>
/// <param name="CloudPhotosOn">iCloud Photos is on: only originals stored on the device are in DCIM.</param>
public sealed record PhotoLibrary(IReadOnlyList<DevicePhoto> Items, bool CloudPhotosOn);

/// <summary>One connection to the media area; operations run one after another.</summary>
public interface IPhotoSession : IDisposable
{
    Task<PhotoLibrary> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>The small JPEG the device keeps for the Photos app, or null when there is none.</summary>
    Task<byte[]?> GetThumbnailAsync(DevicePhoto photo, CancellationToken cancellationToken = default);

    /// <summary>Copies the original.</summary>
    Task CopyAsync(DevicePhoto photo, Stream destination, CancellationToken cancellationToken = default);
}

/// <summary>Photos via AFC (com.apple.afc). Trusted devices only.</summary>
public interface IPhotoService
{
    Task<IPhotoSession> OpenAsync(string udid, CancellationToken cancellationToken = default);
}
