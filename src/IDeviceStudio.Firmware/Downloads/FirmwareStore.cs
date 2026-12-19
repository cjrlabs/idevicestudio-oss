using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using IDeviceStudio.Core.Firmware;

namespace IDeviceStudio.Firmware.Downloads;

/// <summary>
/// Downloads IPSWs into <c>name.ipsw.part</c>, resumes with range requests (also across app starts),
/// then checks size and SHA-256 (or SHA-1 for old builds) and renames it. Only verified files carry the
/// final name, so an existing <c>.ipsw</c> is trusted without hashing it again.
/// </summary>
public sealed class FirmwareStore : IFirmwareStore
{
    private const string PartSuffix = ".part";
    private const int BufferSize = 1 << 20;
    private const int MaxAttempts = 6;
    private const int HResultDiskFull = unchecked((int)0x80070070);

    /// <summary>Kept free on the target drive besides the file itself.</summary>
    private const long FreeSpaceMargin = 512L * 1024 * 1024;

    private static readonly TimeSpan s_reportInterval = TimeSpan.FromMilliseconds(200);

    private readonly HttpClient _http;
    private readonly Func<string> _directory;
    private readonly TimeSpan _stallTimeout;
    private readonly Func<int, TimeSpan> _retryDelay;

    /// <param name="http">Shared client; reads are guarded by a stall timeout, not by HttpClient.Timeout.</param>
    /// <param name="directory">Read on every call, so a changed setting applies to the next download.</param>
    public FirmwareStore(HttpClient http, Func<string> directory)
        : this(http, directory, TimeSpan.FromSeconds(60), attempt => TimeSpan.FromSeconds(Math.Min(30, 2 << attempt)))
    {
    }

    internal FirmwareStore(HttpClient http, Func<string> directory, TimeSpan stallTimeout, Func<int, TimeSpan> retryDelay)
    {
        _http = http;
        _directory = directory;
        _stallTimeout = stallTimeout;
        _retryDelay = retryDelay;
    }

    public string Directory => _directory();

    public FirmwareFileState GetState(FirmwareVersion firmware)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        var path = PathFor(firmware);
        if (File.Exists(path))
        {
            return new FirmwareFileState(path, 0);
        }

        var part = new FileInfo(path + PartSuffix);
        return new FirmwareFileState(null, part.Exists ? part.Length : 0);
    }

    public void Delete(FirmwareVersion firmware)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        var path = PathFor(firmware);
        File.Delete(path);
        File.Delete(path + PartSuffix);
    }

    public async Task<string> DownloadAsync(FirmwareVersion firmware, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        var path = PathFor(firmware);
        if (File.Exists(path))
        {
            return path;
        }

        var hash = ChecksumFor(firmware);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + PartSuffix;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadPartAsync(firmware, part, progress, cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (attempt < MaxAttempts && !cancellationToken.IsCancellationRequested && IsTransient(ex))
            {
                await Task.Delay(_retryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        await VerifyAsync(firmware, part, hash, progress, cancellationToken).ConfigureAwait(false);
        File.Move(part, path, overwrite: true);
        return path;
    }

    /// <summary>The file name Apple uses (one IPSW often serves several models), inside the firmware folder.</summary>
    internal string PathFor(FirmwareVersion firmware)
    {
        var name = Path.GetFileName(Uri.UnescapeDataString(firmware.Url.AbsolutePath));
        if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !name.EndsWith(".ipsw", StringComparison.OrdinalIgnoreCase))
        {
            name = $"{firmware.ProductType}_{firmware.Version}_{firmware.BuildId}_Restore.ipsw".Replace(',', '_');
        }

        return Path.Combine(_directory(), name);
    }

    private static (HashAlgorithmName Algorithm, byte[] Expected)? ChecksumFor(FirmwareVersion firmware)
    {
        if (TryHex(firmware.Sha256, 32) is { } sha256)
        {
            return (HashAlgorithmName.SHA256, sha256);
        }

        if (TryHex(firmware.Sha1, 20) is { } sha1)
        {
            return (HashAlgorithmName.SHA1, sha1);
        }

        // Over HTTP the checksum is the only protection against a tampered file.
        return firmware.Url.Scheme == Uri.UriSchemeHttps
            ? null
            : throw new FirmwareIntegrityException($"No checksum listed for {firmware.BuildId}; refusing an unverifiable HTTP download.");
    }

    private static byte[]? TryHex(string? hex, int length)
    {
        if (hex is null || hex.Length != length * 2)
        {
            return null;
        }

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task DownloadPartAsync(FirmwareVersion firmware, string part, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (firmware.Size > 0 && existing > firmware.Size)
        {
            File.Delete(part);
            existing = 0;
        }

        if (firmware.Size > 0 && existing == firmware.Size)
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, firmware.Url);
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // The part is complete (size unknown) or stale: start over, the checksum decides.
            File.Delete(part);
            throw new HttpRequestException("Range not satisfiable, restarting the download.", null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (!append)
        {
            existing = 0;
        }

        var total = firmware.Size > 0 ? firmware.Size : response.Content.Headers.ContentLength is { } length ? existing + length : 0;
        EnsureFreeSpace(part, total - existing);

        await using var file = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var buffer = new byte[BufferSize];
        var done = existing;
        var resumed = existing;
        var lastReport = Stopwatch.StartNew();
        progress?.Report(new DownloadProgress(DownloadPhase.Downloading, done, total, resumed));
        while (true)
        {
            stall.CancelAfter(_stallTimeout);
            int read;
            try
            {
                read = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"No data for {_stallTimeout.TotalSeconds:0} s.");
            }

            if (read == 0)
            {
                break;
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            done += read;
            if (lastReport.Elapsed >= s_reportInterval)
            {
                lastReport.Restart();
                progress?.Report(new DownloadProgress(DownloadPhase.Downloading, done, total, resumed));
            }
        }

        progress?.Report(new DownloadProgress(DownloadPhase.Downloading, done, total, resumed));
        if (total > 0 && done < total)
        {
            // Connection ended early: retry resumes from here.
            throw new IOException($"Connection closed after {done} of {total} bytes.", new SocketException((int)SocketError.ConnectionReset));
        }
    }

    private static async Task VerifyAsync(FirmwareVersion firmware, string part, (HashAlgorithmName Algorithm, byte[] Expected)? hash, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var length = new FileInfo(part).Length;
        if (firmware.Size > 0 && length != firmware.Size)
        {
            File.Delete(part);
            throw new FirmwareIntegrityException($"Size mismatch: expected {firmware.Size} bytes, got {length}.");
        }

        if (hash is not { } expected)
        {
            return;
        }

        using var hasher = IncrementalHash.CreateHash(expected.Algorithm);
        await using (var file = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true))
        {
            var buffer = new byte[BufferSize];
            long done = 0;
            var lastReport = Stopwatch.StartNew();
            progress?.Report(new DownloadProgress(DownloadPhase.Verifying, 0, length));
            int read;
            while ((read = await file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
                done += read;
                if (lastReport.Elapsed >= s_reportInterval)
                {
                    lastReport.Restart();
                    progress?.Report(new DownloadProgress(DownloadPhase.Verifying, done, length));
                }
            }

            progress?.Report(new DownloadProgress(DownloadPhase.Verifying, done, length));
        }

        if (!hasher.GetHashAndReset().AsSpan().SequenceEqual(expected.Expected))
        {
            File.Delete(part);
            throw new FirmwareIntegrityException($"{expected.Algorithm.Name} mismatch for {firmware.BuildId}; the file was deleted.");
        }
    }

    private static void EnsureFreeSpace(string path, long needed)
    {
        if (needed <= 0 || Path.GetPathRoot(Path.GetFullPath(path)) is not { Length: > 0 } root)
        {
            return;
        }

        var drive = new DriveInfo(root);
        if (drive.IsReady && drive.AvailableFreeSpace < needed + FreeSpaceMargin)
        {
            throw new IOException($"Not enough space on {root}: {needed + FreeSpaceMargin} bytes needed, {drive.AvailableFreeSpace} free.", HResultDiskFull);
        }
    }

    /// <summary>Network trouble worth a resume; disk errors and integrity failures are not.</summary>
    internal static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null or HttpStatusCode.RequestedRangeNotSatisfiable or >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } => true,
        HttpIOException or TimeoutException => true,
        TaskCanceledException { InnerException: TimeoutException } => true,
        IOException { InnerException: SocketException } => true,
        _ => false,
    };
}
