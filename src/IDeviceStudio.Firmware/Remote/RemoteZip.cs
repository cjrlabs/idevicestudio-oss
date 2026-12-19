using System.IO.Compression;

namespace IDeviceStudio.Firmware.Remote;

/// <summary>Reads single entries of a remote ZIP (IPSW) without downloading the whole file.</summary>
internal static class RemoteZip
{
    /// <exception cref="FileNotFoundException">The entry is not in the archive.</exception>
    /// <exception cref="InvalidDataException">The entry is larger than <paramref name="maxSize"/> or the ZIP is malformed.</exception>
    public static async Task<byte[]> ReadEntryAsync(HttpClient http, Uri uri, string entryName, long maxSize, CancellationToken cancellationToken)
    {
        await using var stream = await HttpRangeStream.OpenAsync(http, uri, cancellationToken).ConfigureAwait(false);
        await using var zip = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        var entry = zip.GetEntry(entryName) ?? throw new FileNotFoundException($"{entryName} is not in the archive.");
        if (entry.Length > maxSize)
        {
            throw new InvalidDataException($"{entryName} is {entry.Length} bytes (limit {maxSize}).");
        }

        await using var content = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        var result = new byte[entry.Length];
        await content.ReadExactlyAsync(result, cancellationToken).ConfigureAwait(false);
        return result;
    }
}
