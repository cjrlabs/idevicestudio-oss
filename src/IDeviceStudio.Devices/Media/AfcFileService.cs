using IDeviceStudio.Core.Media;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Media;

/// <summary>Media area (com.apple.afc) and app documents (house_arrest VendDocuments) via AFC.</summary>
public sealed class AfcFileService : IFileService
{
    public Task<IFileSession> OpenAsync(string udid, string? bundleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run<IFileSession>(() => Session.Open(udid, bundleId), cancellationToken);
    }

    /// <summary>"a/b" + "c" → "a/b/c"; root "" + "c" → "c".</summary>
    internal static string Combine(string folder, string name) => folder.Length == 0 ? name : folder.TrimEnd('/') + "/" + name;

    private sealed class Session : IFileSession
    {
        private readonly NativeDevice _device;
        private readonly LockdownClient _lockdown;
        private readonly AfcClient _afc;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private Session(NativeDevice device, LockdownClient lockdown, AfcClient afc, string root)
        {
            _device = device;
            _lockdown = lockdown;
            _afc = afc;
            Root = root;
        }

        public string Root { get; }

        public static Session Open(string udid, string? bundleId)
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

                var afc = bundleId is null
                    ? AfcClient.Start(device, lockdown, AfcClient.MediaServiceName)
                    : AfcClient.StartForAppDocuments(device, lockdown, bundleId);
                return new Session(device, lockdown, afc, bundleId is null ? string.Empty : "/Documents");
            }
            catch
            {
                lockdown?.Dispose();
                device.Dispose();
                throw;
            }
        }

        public Task<IReadOnlyList<DeviceFileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
            => RunAsync<IReadOnlyList<DeviceFileEntry>>(
                () =>
                {
                    var entries = new List<DeviceFileEntry>();
                    foreach (var name in _afc.ListDirectory(path.Length == 0 ? "." : path))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var full = Combine(path, name);
                        AfcFileInfo info;
                        try
                        {
                            info = _afc.GetFileInfo(full);
                        }
                        catch (AfcException)
                        {
                            continue; // vanished or not readable
                        }

                        entries.Add(new DeviceFileEntry(name, full, info.IsDirectory, info.Size, info.Modified));
                    }

                    return [.. entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
                },
                cancellationToken);

        public Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken = default)
            => RunAsync(() => { _afc.CopyTo(path, destination, cancellationToken); return true; }, cancellationToken);

        public Task UploadAsync(Stream source, string path, Action<long>? written = null, CancellationToken cancellationToken = default)
            => RunAsync(() => { _afc.Upload(source, path, written, cancellationToken); return true; }, cancellationToken);

        public Task MakeDirectoryAsync(string path, CancellationToken cancellationToken = default)
            => RunAsync(() => { _afc.MakeDirectory(path); return true; }, cancellationToken);

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
            => RunAsync(() => { _afc.RemoveRecursive(path); return true; }, cancellationToken);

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
