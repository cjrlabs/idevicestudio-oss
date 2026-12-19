using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Core.Firmware;

/// <summary>One IPSW for one device model, as listed by ipsw.me.</summary>
public sealed record FirmwareVersion
{
    /// <summary>e.g. iPhone10,1.</summary>
    public required string ProductType { get; init; }

    /// <summary>e.g. 16.7.16.</summary>
    public required string Version { get; init; }

    /// <summary>e.g. 20H392.</summary>
    public required string BuildId { get; init; }

    /// <summary>Apple CDN URL of the IPSW.</summary>
    public required Uri Url { get; init; }

    public long Size { get; init; }

    /// <summary>Lowercase hex; null if ipsw.me does not know it.</summary>
    public string? Sha256 { get; init; }

    public string? Sha1 { get; init; }

    public DateTimeOffset? ReleaseDate { get; init; }

    /// <summary>ipsw.me's signing flag. Can lag behind Apple; confirm with <see cref="ISigningChecker"/>.</summary>
    public bool ListedAsSigned { get; init; }
}

/// <summary>Firmware list of one model plus the hardware values TSS needs.</summary>
public sealed record DeviceFirmwares
{
    public required string ProductType { get; init; }

    /// <summary>e.g. "iPhone 8 (Global)".</summary>
    public string? Name { get; init; }

    public uint ChipId { get; init; }

    /// <summary>Board of the first listed board config. Devices with several boards (e.g. two chip vendors) share builds.</summary>
    public uint BoardId { get; init; }

    /// <summary>Newest first.</summary>
    public required IReadOnlyList<FirmwareVersion> Firmwares { get; init; }
}

public enum SigningState
{
    /// <summary>Apple issued a ticket: the build can be restored right now.</summary>
    ConfirmedSigned,

    /// <summary>Apple refused (status 94): the build cannot be restored.</summary>
    ConfirmedNotSigned,

    /// <summary>The check did not complete (network, manifest, unexpected answer).</summary>
    Unknown,
}

public sealed record SigningResult(SigningState State, string? Detail = null);

/// <summary>Firmware lists from ipsw.me. Sends only the model identifier, no device data.</summary>
public interface IFirmwareCatalog
{
    /// <exception cref="HttpRequestException">Network or service failure.</exception>
    /// <exception cref="TaskCanceledException">Timeout (without cancellation requested by the caller).</exception>
    Task<DeviceFirmwares> GetFirmwaresAsync(string productType, CancellationToken cancellationToken = default);
}

/// <summary>
/// Asks Apple's TSS server whether a build is signed for a model. Uses a random ECID and nonces: no
/// data of a real device is sent.
/// </summary>
public interface ISigningChecker
{
    Task<SigningResult> CheckAsync(DeviceFirmwares device, FirmwareVersion firmware, CancellationToken cancellationToken = default);
}

public enum DownloadPhase
{
    Downloading,

    /// <summary>Checksum of the complete file.</summary>
    Verifying,
}

/// <param name="Phase">Downloading or verifying.</param>
/// <param name="Done">Bytes downloaded (or hashed) so far.</param>
/// <param name="Total">Expected bytes; 0 if unknown.</param>
/// <param name="Resumed">Bytes that were already there when this download (re)started; speed counts the rest.</param>
public readonly record struct DownloadProgress(DownloadPhase Phase, long Done, long Total, long Resumed = 0);

/// <summary>What is on disk for one IPSW.</summary>
/// <param name="Path">The verified IPSW, or null.</param>
/// <param name="PartialBytes">Bytes of an interrupted download that can be resumed.</param>
public sealed record FirmwareFileState(string? Path, long PartialBytes)
{
    public bool IsDownloaded => Path is not null;
}

/// <summary>The downloaded file does not match the size or checksum ipsw.me lists. It was deleted.</summary>
public sealed class FirmwareIntegrityException : Exception
{
    public FirmwareIntegrityException()
    {
    }

    public FirmwareIntegrityException(string message)
        : base(message)
    {
    }

    public FirmwareIntegrityException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// IPSW files in the user's firmware folder. Downloads only from Apple, resume after interruptions and
/// are checked against the listed checksum before they count as downloaded.
/// </summary>
public interface IFirmwareStore
{
    /// <summary>Current firmware folder (a setting).</summary>
    string Directory { get; }

    FirmwareFileState GetState(FirmwareVersion firmware);

    /// <summary>Downloads (or resumes) and verifies; returns the path of the verified IPSW.</summary>
    /// <exception cref="HttpRequestException">Network failure after retries.</exception>
    /// <exception cref="IOException">Disk full or file in use.</exception>
    /// <exception cref="FirmwareIntegrityException">Size or checksum mismatch, or no checksum for an HTTP download.</exception>
    Task<string> DownloadAsync(FirmwareVersion firmware, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken = default);

    /// <summary>Deletes the IPSW and any partial download.</summary>
    void Delete(FirmwareVersion firmware);
}

public enum BlobOutcome
{
    Saved,

    /// <summary>Apple does not sign this build (any more).</summary>
    NotSigned,

    /// <summary>No IMG4 device (A6 and older), or no manifest/identity: nothing to save.</summary>
    NotSupported,

    /// <summary>Network or unexpected answer; try again later.</summary>
    Failed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Path">The .shsh2 file when saved.</param>
/// <param name="Detail">Technical reason otherwise.</param>
public sealed record BlobResult(BlobOutcome Outcome, string? Path = null, string? Detail = null);

/// <summary>
/// Saves SHSH blobs (Apple's signature for one device and build) as .shsh2, with the ApNonce derived from
/// a fixed generator so they can be used later with futurerestore. Sends the device's ECID to Apple: only
/// on explicit user action.
/// </summary>
public interface IShshSaver
{
    Task<BlobResult> SaveAsync(ChipIdentity device, string productType, FirmwareVersion firmware, string directory, CancellationToken cancellationToken = default);
}
