using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Firmware;
using IDeviceStudio.Firmware.Remote;
using IDeviceStudio.Native;

namespace IDeviceStudio.Firmware;

/// <summary>
/// Asks Apple's TSS server (gs.apple.com) whether a build is signed, like tsschecker does: the
/// BuildManifest is read out of the IPSW with range requests, the request is built with libtatsu and
/// carries a random ECID and random nonces, so no data of a real device is sent.
/// </summary>
public sealed class TssSigningChecker : ISigningChecker, IShshSaver
{
    /// <summary>The generator most blob tools use (tsschecker, TSS Saver); futurerestore sets it on the device.</summary>
    internal const ulong Generator = 0x1111111111111111;

    internal static readonly Uri TssUri = new("https://gs.apple.com/TSS/controller?action=2");

    /// <summary>Apple's "This device isn't eligible for the requested build."</summary>
    internal const int StatusNotSigned = 94;

    // Manifests are 0.1–3 MB; anything far larger is not a manifest.
    private const long MaxManifestSize = 32L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly HttpClient _tss;
    private readonly ConcurrentDictionary<Uri, Task<byte[]>> _manifests = new();

    /// <param name="http">For Apple's CDN (manifest range requests).</param>
    /// <param name="userAgent">Sent to gs.apple.com.</param>
    public TssSigningChecker(HttpClient http, string userAgent)
    {
        _http = http;
        _tss = AppleTssHttp.Create(userAgent);
    }

    public async Task<SigningResult> CheckAsync(DeviceFirmwares device, FirmwareVersion firmware, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(firmware);
        if (device.ChipId == 0)
        {
            return new SigningResult(SigningState.Unknown, "Chip ID unknown.");
        }

        byte[] request;
        try
        {
            var manifest = await GetManifestAsync(firmware.Url, cancellationToken).ConfigureAwait(false);
            request = TssRequestBuilder.BuildApRequest(manifest, RandomDevice(device.ChipId, device.BoardId), UsesImg4(device.ChipId));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or FileNotFoundException or TssException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _manifests.TryRemove(firmware.Url, out _);
            return new SigningResult(SigningState.Unknown, ex.Message);
        }

        try
        {
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
            using var response = await _tss.PostAsync(TssUri, content, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseResponse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // TaskCanceledException without our token: the HttpClient timeout.
            return new SigningResult(SigningState.Unknown, ex.Message);
        }
    }

    /// <summary>
    /// Apple answers "STATUS=0&amp;MESSAGE=SUCCESS&amp;REQUEST_STRING=&lt;plist&gt;" or "STATUS=94&amp;MESSAGE=...".
    /// </summary>
    internal static SigningResult ParseResponse(string body)
    {
        var status = ReadField(body, "STATUS");
        var message = ReadField(body, "MESSAGE");
        if (!int.TryParse(status, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
        {
            return new SigningResult(SigningState.Unknown, "Unexpected TSS answer.");
        }

        if (code == StatusNotSigned)
        {
            return new SigningResult(SigningState.ConfirmedNotSigned, message);
        }

        // A success without a ticket is not a confirmation.
        return code == 0 && (body.Contains("ApImg4Ticket", StringComparison.Ordinal) || body.Contains("APTicket", StringComparison.Ordinal))
            ? new SigningResult(SigningState.ConfirmedSigned)
            : new SigningResult(SigningState.Unknown, $"TSS status {code}: {message}");
    }

    /// <summary>A7 (0x8960) and newer use IMG4; the 32-bit chips up to A6X (0x8955) IMG3.</summary>
    internal static bool UsesImg4(uint chipId) => chipId is not (>= 0x8720 and <= 0x8955);

    /// <summary>A12 (0x8020) and newer, and the M1 Pro/Max family (0x6000…), use 32-byte nonces; older chips 20.</summary>
    internal static int ApNonceLength(uint chipId) => chipId is >= 0x8020 or (>= 0x6000 and < 0x7000) ? 32 : 20;

    internal static TssDevice RandomDevice(uint chipId, uint boardId)
    {
        // Real ECIDs are 64-bit values well below 2^52; stay in that range.
        var ecid = (BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) % 0xF_FFFF_0000_0000) + 0x1_0000_0000;
        return new TssDevice(chipId, boardId, ecid, RandomNumberGenerator.GetBytes(ApNonceLength(chipId)), new byte[20]);
    }

    public async Task<BlobResult> SaveAsync(ChipIdentity device, string productType, FirmwareVersion firmware, string directory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(firmware);
        if (!UsesImg4(device.ChipId))
        {
            return new BlobResult(BlobOutcome.NotSupported, Detail: "IMG3 device: no generator-based blobs.");
        }

        var apNonce = NonceFromGenerator(Generator, device.ChipId);
        byte[] request;
        try
        {
            var manifest = await GetManifestAsync(firmware.Url, cancellationToken).ConfigureAwait(false);
            request = TssRequestBuilder.BuildApRequest(manifest, new TssDevice(device.ChipId, device.BoardId, device.Ecid, apNonce, new byte[20]), img4: true);
        }
        catch (TssException ex)
        {
            return new BlobResult(BlobOutcome.NotSupported, Detail: ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or FileNotFoundException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _manifests.TryRemove(firmware.Url, out _);
            return new BlobResult(BlobOutcome.Failed, Detail: ex.Message);
        }

        string body;
        try
        {
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
            using var response = await _tss.PostAsync(TssUri, content, cancellationToken).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new BlobResult(BlobOutcome.Failed, Detail: ex.Message);
        }

        var signing = ParseResponse(body);
        if (signing.State == SigningState.ConfirmedNotSigned)
        {
            return new BlobResult(BlobOutcome.NotSigned, Detail: signing.Detail);
        }

        if (signing.State != SigningState.ConfirmedSigned || ReadRequestString(body) is not { } ticket)
        {
            return new BlobResult(BlobOutcome.Failed, Detail: signing.Detail ?? "No ticket in the answer.");
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, BlobFileName(device, productType, firmware, apNonce));
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, AddGenerator(ticket, Generator), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
        return new BlobResult(BlobOutcome.Saved, path);
    }

    /// <summary>
    /// The ApNonce the device will have once the generator is set: SHA-1 of the generator (little endian)
    /// up to A11, the first 32 bytes of SHA-384 from A12 on.
    /// </summary>
    internal static byte[] NonceFromGenerator(ulong generator, uint chipId)
    {
        var bytes = BitConverter.GetBytes(generator);
        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

#pragma warning disable CA5350 // Not for security: this is how the device derives its nonce from the generator.
        return ApNonceLength(chipId) == 32 ? SHA384.HashData(bytes)[..32] : SHA1.HashData(bytes);
#pragma warning restore CA5350
    }

    /// <summary>TSS Saver's naming: ECID_ProductType_BoardConfig_Version-Build_ApNonce.shsh2 (ECID in decimal).</summary>
    internal static string BlobFileName(ChipIdentity device, string productType, FirmwareVersion firmware, byte[] apNonce)
    {
        var board = string.IsNullOrEmpty(device.HardwareModel) ? string.Empty : "_" + device.HardwareModel.ToLowerInvariant();
        var name = string.Create(CultureInfo.InvariantCulture, $"{device.Ecid}_{productType}{board}_{firmware.Version}-{firmware.BuildId}_{Convert.ToHexStringLower(apNonce)}.shsh2");
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }

    /// <summary>The ticket plist: everything after REQUEST_STRING= (raw: base64 data may contain '+').</summary>
    internal static string? ReadRequestString(string body)
    {
        const string Marker = "REQUEST_STRING=";
        var start = body.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var plist = body[(start + Marker.Length)..];
        return plist.Contains("<plist", StringComparison.Ordinal) ? plist : null;
    }

    /// <summary>.shsh2 = the ticket plist plus the generator, so the nonce can be reproduced on the device.</summary>
    internal static string AddGenerator(string ticketPlist, ulong generator)
    {
        var end = ticketPlist.LastIndexOf("</dict>", StringComparison.Ordinal);
        if (end < 0)
        {
            throw new InvalidDataException("Ticket is not a plist dictionary.");
        }

        var entry = string.Create(CultureInfo.InvariantCulture, $"\t<key>generator</key>\n\t<string>0x{generator:x16}</string>\n");
        return ticketPlist[..end] + entry + ticketPlist[end..];
    }

    private Task<byte[]> GetManifestAsync(Uri ipsw, CancellationToken cancellationToken)
        => _manifests.GetOrAdd(ipsw, uri => RemoteZip.ReadEntryAsync(_http, uri, "BuildManifest.plist", MaxManifestSize, CancellationToken.None))
            .WaitAsync(cancellationToken);

    private static string? ReadField(string body, string name)
    {
        var prefix = name + "=";
        var start = body.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : body.IndexOf("&" + prefix, StringComparison.Ordinal) is var i and >= 0 ? i + prefix.Length + 1 : -1;
        if (start < 0)
        {
            return null;
        }

        var end = body.IndexOf('&', start);
        var value = end < 0 ? body[start..] : body[start..end];
        return Uri.UnescapeDataString(value.Replace('+', ' '));
    }
}
