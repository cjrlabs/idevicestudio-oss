using IDeviceStudio.Core.Media;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Media;

/// <summary>
/// Camera roll via AFC: originals in DCIM/1xxAPPLE, thumbnails the Photos app keeps in
/// PhotoData/Thumbnails/V2/&lt;original path&gt;/5005.JPG (iPadOS 26, ~36 KB).
/// </summary>
public sealed class AfcPhotoService : IPhotoService
{
    public Task<IPhotoSession> OpenAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run<IPhotoSession>(() => Session.Open(udid), cancellationToken);
    }

    internal static MediaKind? KindOf(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".JPG" or ".JPEG" or ".HEIC" or ".HEIF" or ".PNG" or ".GIF" or ".DNG" or ".TIF" or ".TIFF" or ".WEBP" => MediaKind.Photo,
        ".MOV" or ".MP4" or ".M4V" or ".AVI" => MediaKind.Video,
        _ => null, // .AAE edit sidecars and others
    };

    internal static string ThumbnailPath(string path) => $"PhotoData/Thumbnails/V2/{path}/5005.JPG";

    private sealed class Session : IPhotoSession
    {
        private const long MaxOriginalAsThumbnail = 8 * 1024 * 1024;

        private readonly NativeDevice _device;
        private readonly LockdownClient _lockdown;
        private readonly AfcClient _afc;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private Session(NativeDevice device, LockdownClient lockdown, AfcClient afc)
        {
            _device = device;
            _lockdown = lockdown;
            _afc = afc;
        }

        public static Session Open(string udid)
        {
            var device = NativeDevice.Open(udid);
            LockdownClient? lockdown = null;
            try
            {
                try
                {
                    lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                }
                catch (LockdownException ex) when (ex.Error.IsPairingProblem())
                {
                    throw new InvalidOperationException("The device does not trust this computer.", ex);
                }

                var afc = AfcClient.Start(device, lockdown, AfcClient.MediaServiceName);
                return new Session(device, lockdown, afc);
            }
            catch
            {
                lockdown?.Dispose();
                device.Dispose();
                throw;
            }
        }

        public Task<PhotoLibrary> ListAsync(CancellationToken cancellationToken = default)
            => RunAsync(
                () =>
                {
                    var items = new List<DevicePhoto>();
                    foreach (var folder in _afc.ListDirectory("DCIM").Where(f => !f.StartsWith('.')))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var dir = "DCIM/" + folder;
                        if (!_afc.GetFileInfo(dir).IsDirectory)
                        {
                            continue;
                        }

                        foreach (var name in _afc.ListDirectory(dir))
                        {
                            if (KindOf(name) is not { } kind)
                            {
                                continue;
                            }

                            var path = dir + "/" + name;
                            var info = _afc.GetFileInfo(path);
                            items.Add(new DevicePhoto(path, name, info.Size, info.Modified, kind));
                        }
                    }

                    var cloud = HasCloudMarker();
                    return new PhotoLibrary([.. items.OrderByDescending(p => p.Modified).ThenByDescending(p => p.Path, StringComparer.Ordinal)], cloud);
                },
                cancellationToken);

        /// <summary>iCloud Photos marker. iOS 3 has no PhotoData folder at all (iPhone 2G/3G): that means "no".</summary>
        private bool HasCloudMarker()
        {
            try
            {
                return _afc.ListDirectory("PhotoData").Contains("cpl_enabled_marker");
            }
            catch (AfcException ex) when (ex.Error == AfcError.ObjectNotFound)
            {
                return false;
            }
        }

        public Task<byte[]?> GetThumbnailAsync(DevicePhoto photo, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(photo);
            return RunAsync(
                () =>
                {
                    try
                    {
                        using var buffer = new MemoryStream();
                        _afc.CopyTo(ThumbnailPath(photo.Path), buffer, cancellationToken);
                        return buffer.ToArray();
                    }
                    catch (AfcException)
                    {
                    }

                    // No thumbnail: small JPEG/PNG originals still make a picture; HEIC and videos do not.
                    var extension = Path.GetExtension(photo.Name).ToUpperInvariant();
                    if (extension is ".JPG" or ".JPEG" or ".PNG" && photo.Size <= MaxOriginalAsThumbnail)
                    {
                        using var buffer = new MemoryStream();
                        _afc.CopyTo(photo.Path, buffer, cancellationToken);
                        return buffer.ToArray();
                    }

                    return null;
                },
                cancellationToken);
        }

        public Task CopyAsync(DevicePhoto photo, Stream destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(photo);
            ArgumentNullException.ThrowIfNull(destination);
            return RunAsync(
                () =>
                {
                    _afc.CopyTo(photo.Path, destination, cancellationToken);
                    return true;
                },
                cancellationToken);
        }

        public void Dispose()
        {
            _gate.Wait();
            try
            {
                _afc.Dispose();
                _lockdown.Dispose();
                _device.Dispose();
            }
            finally
            {
                _gate.Release();
                _gate.Dispose();
            }
        }

        private async Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await Task.Run(action, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
