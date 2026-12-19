using System.Globalization;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>Attributes of an AFC path.</summary>
public readonly record struct AfcFileInfo(long Size, DateTimeOffset? Modified, bool IsDirectory);

/// <summary>
/// AFC file access on one lockdown service (com.apple.afc, com.apple.crashreportcopymobile …).
/// Paths are relative to the service root. Not thread-safe: use one client per operation.
/// </summary>
public sealed unsafe class AfcClient : IDisposable
{
    private const int ChunkSize = 64 * 1024;

    /// <summary>The media area (/var/mobile/Media): DCIM, PublicStaging, Books …</summary>
    public const string MediaServiceName = "com.apple.afc";

    private readonly AfcSafeHandle _handle;
    private readonly HouseArrestSafeHandle? _houseArrest;

    private AfcClient(AfcSafeHandle handle, HouseArrestSafeHandle? houseArrest = null)
    {
        _handle = handle;
        _houseArrest = houseArrest;
    }

    /// <summary>
    /// AFC on an app's Documents folder (apps with UIFileSharingEnabled), via house_arrest "VendDocuments".
    /// The root holds "Documents"; paths start with /Documents.
    /// </summary>
    /// <exception cref="HouseArrestException">The device refused (no such app, no file sharing).</exception>
    public static AfcClient StartForAppDocuments(NativeDevice device, LockdownClient lockdown, string bundleId)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);
        ArgumentException.ThrowIfNullOrEmpty(bundleId);

        HouseArrestSafeHandle houseArrest;
        using (var service = lockdown.StartService("com.apple.mobile.house_arrest"))
        {
            var error = LibIMobileDevice.house_arrest_client_new(device.Handle, service, out var raw);
            if (error != HouseArrestError.Success)
            {
                if (raw != 0)
                {
                    _ = LibIMobileDevice.house_arrest_client_free(raw);
                }

                throw new HouseArrestException(error, "house_arrest_client_new");
            }

            houseArrest = new HouseArrestSafeHandle(raw, device.Handle);
        }

        try
        {
            var sent = LibIMobileDevice.house_arrest_send_command(houseArrest, "VendDocuments", bundleId);
            if (sent != HouseArrestError.Success)
            {
                throw new HouseArrestException(sent, "house_arrest_send_command(VendDocuments)");
            }

            var result = LibIMobileDevice.house_arrest_get_result(houseArrest, out var dict);
            using (dict)
            {
                if (result != HouseArrestError.Success)
                {
                    throw new HouseArrestException(result, "house_arrest_get_result");
                }

                if (!dict.IsInvalid && Plist.PlistReader.Read(dict) is Plist.PlistDict answer && answer.GetString("Error") is { } refused)
                {
                    throw new HouseArrestException(HouseArrestError.UnknownError, "VendDocuments", refused);
                }
            }

            var afcError = LibIMobileDevice.afc_client_new_from_house_arrest_client(houseArrest, out var client);
            if (afcError != AfcError.Success)
            {
                if (client != 0)
                {
                    _ = LibIMobileDevice.afc_client_free(client);
                }

                throw new AfcException(afcError, "afc_client_new_from_house_arrest_client");
            }

            return new AfcClient(new AfcSafeHandle(client, device.Handle), houseArrest);
        }
        catch
        {
            houseArrest.Dispose();
            throw;
        }
    }

    /// <summary>Starts <paramref name="serviceName"/> via lockdown (needs a trusted session) and connects AFC to it.</summary>
    public static AfcClient Start(NativeDevice device, LockdownClient lockdown, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);
        ArgumentException.ThrowIfNullOrEmpty(serviceName);

        using var service = lockdown.StartService(serviceName);
        var error = LibIMobileDevice.afc_client_new(device.Handle, service, out var client);
        if (error != AfcError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.afc_client_free(client);
            }

            throw new AfcException(error, $"afc_client_new({serviceName})");
        }

        return new AfcClient(new AfcSafeHandle(client, device.Handle));
    }

    /// <summary>Entry names in <paramref name="path"/>, without "." and "..".</summary>
    public IReadOnlyList<string> ListDirectory(string path)
    {
        Check(LibIMobileDevice.afc_read_directory(_handle, path, out var list), "afc_read_directory", path);
        var names = LibIMobileDevice.TakeStringList(list);
        names.RemoveAll(n => n is "." or ".." or "");
        return names;
    }

    public AfcFileInfo GetFileInfo(string path)
    {
        Check(LibIMobileDevice.afc_get_file_info(_handle, path, out var info), "afc_get_file_info", path);
        return ParseFileInfo(LibIMobileDevice.TakeStringList(info));
    }

    /// <summary>Streams a file from the device into <paramref name="destination"/>.</summary>
    public void CopyTo(string path, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Check(LibIMobileDevice.afc_file_open(_handle, path, AfcFileMode.ReadOnly, out var file), "afc_file_open", path);
        try
        {
            var buffer = new byte[ChunkSize];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint read;
                AfcError error;
                fixed (byte* p = buffer)
                {
                    error = LibIMobileDevice.afc_file_read(_handle, file, p, (uint)buffer.Length, out read);
                }

                if (error == AfcError.EndOfData || (error == AfcError.Success && read == 0))
                {
                    break;
                }

                Check(error, "afc_file_read", path);
                destination.Write(buffer, 0, (int)read);
            }
        }
        finally
        {
            _ = LibIMobileDevice.afc_file_close(_handle, file);
        }
    }

    /// <summary>Reads at most <paramref name="maxBytes"/> from the start of a file (one round trip for small values).</summary>
    public byte[] ReadPrefix(string path, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        Check(LibIMobileDevice.afc_file_open(_handle, path, AfcFileMode.ReadOnly, out var file), "afc_file_open", path);
        try
        {
            var buffer = new byte[maxBytes];
            var total = 0;
            while (total < maxBytes)
            {
                uint read;
                AfcError error;
                fixed (byte* p = &buffer[total])
                {
                    error = LibIMobileDevice.afc_file_read(_handle, file, p, (uint)(maxBytes - total), out read);
                }

                if (error == AfcError.EndOfData || (error == AfcError.Success && read == 0))
                {
                    break;
                }

                Check(error, "afc_file_read", path);
                total += (int)read;
            }

            return buffer.AsSpan(0, total).ToArray();
        }
        finally
        {
            _ = LibIMobileDevice.afc_file_close(_handle, file);
        }
    }

    /// <summary>Creates the directory (and parents); no error when it exists.</summary>
    public void MakeDirectory(string path) => Check(LibIMobileDevice.afc_make_directory(_handle, path), "afc_make_directory", path);

    /// <summary>Writes <paramref name="source"/> to <paramref name="path"/> (created or truncated).</summary>
    /// <param name="source">Read to the end.</param>
    /// <param name="path">Target on the device.</param>
    /// <param name="written">Bytes written so far, after each chunk.</param>
    /// <param name="cancellationToken">Checked between chunks.</param>
    public void Upload(Stream source, string path, Action<long>? written = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        Check(LibIMobileDevice.afc_file_open(_handle, path, AfcFileMode.WriteOnly, out var file), "afc_file_open", path);
        try
        {
            var buffer = new byte[ChunkSize];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var offset = 0;
                while (offset < read)
                {
                    uint done;
                    AfcError error;
                    fixed (byte* p = &buffer[offset])
                    {
                        error = LibIMobileDevice.afc_file_write(_handle, file, p, (uint)(read - offset), out done);
                    }

                    Check(error, "afc_file_write", path);
                    if (done == 0)
                    {
                        throw new AfcException(AfcError.UnknownError, $"afc_file_write({path}) wrote nothing");
                    }

                    offset += (int)done;
                }

                total += read;
                written?.Invoke(total);
            }
        }
        finally
        {
            _ = LibIMobileDevice.afc_file_close(_handle, file);
        }
    }

    public void Remove(string path) => Check(LibIMobileDevice.afc_remove_path(_handle, path), "afc_remove_path", path);

    /// <summary>Removes a file, or a directory with everything in it.</summary>
    public void RemoveRecursive(string path) => Check(LibIMobileDevice.afc_remove_path_and_contents(_handle, path), "afc_remove_path_and_contents", path);

    public void Dispose()
    {
        _handle.Dispose();
        _houseArrest?.Dispose();
    }

    /// <summary>AFC answers flat key/value pairs: st_size, st_mtime (ns since 1970), st_ifmt (S_IFREG, S_IFDIR …).</summary>
    internal static AfcFileInfo ParseFileInfo(IReadOnlyList<string> pairs)
    {
        long size = 0;
        DateTimeOffset? modified = null;
        var isDirectory = false;
        for (var i = 0; i + 1 < pairs.Count; i += 2)
        {
            var value = pairs[i + 1];
            switch (pairs[i])
            {
                case "st_size" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var s):
                    size = s;
                    break;
                case "st_mtime" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ns):
                    modified = DateTimeOffset.FromUnixTimeMilliseconds(ns / 1_000_000);
                    break;
                case "st_ifmt":
                    isDirectory = value == "S_IFDIR";
                    break;
            }
        }

        return new AfcFileInfo(size, modified, isDirectory);
    }

    private static void Check(AfcError error, string operation, string path)
    {
        if (error != AfcError.Success)
        {
            throw new AfcException(error, $"{operation}({path})");
        }
    }
}
