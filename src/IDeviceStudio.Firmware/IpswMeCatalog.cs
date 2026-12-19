using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using IDeviceStudio.Core.Firmware;

namespace IDeviceStudio.Firmware;

/// <summary>
/// Firmware lists from the ipsw.me API v4 (no key, no account). Only the model identifier is sent.
/// Results are kept for a few minutes: the page asks again on every device switch.
/// </summary>
public sealed class IpswMeCatalog : IFirmwareCatalog
{
    internal static readonly Uri BaseUri = new("https://api.ipsw.me/v4/");
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, DeviceFirmwares Value)> _cache = new(StringComparer.Ordinal);

    public IpswMeCatalog(HttpClient http, TimeProvider? time = null)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
    }

    public async Task<DeviceFirmwares> GetFirmwaresAsync(string productType, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(productType);
        if (_cache.TryGetValue(productType, out var hit) && _time.GetUtcNow() - hit.Fetched < CacheDuration)
        {
            return hit.Value;
        }

        var uri = new Uri(BaseUri, "device/" + Uri.EscapeDataString(productType) + "?type=ipsw");
        var dto = await _http.GetFromJsonAsync(uri, IpswMeJsonContext.Default.DeviceDto, cancellationToken).ConfigureAwait(false)
            ?? throw new HttpRequestException("ipsw.me returned no data.");
        var result = Map(productType, dto);
        _cache[productType] = (_time.GetUtcNow(), result);
        return result;
    }

    internal static DeviceFirmwares Map(string productType, DeviceDto dto)
    {
        var firmwares = new List<FirmwareVersion>(dto.Firmwares?.Count ?? 0);
        foreach (var f in dto.Firmwares ?? [])
        {
            if (f.Version is null || f.BuildId is null || !Uri.TryCreate(f.Url, UriKind.Absolute, out var url) || !IsAppleDownload(url))
            {
                continue;
            }

            firmwares.Add(new FirmwareVersion
            {
                ProductType = productType,
                Version = f.Version,
                BuildId = f.BuildId,
                Url = url,
                Size = f.FileSize,
                Sha256 = f.Sha256Sum?.ToLowerInvariant(),
                Sha1 = f.Sha1Sum?.ToLowerInvariant(),
                ReleaseDate = f.ReleaseDate,
                ListedAsSigned = f.Signed,
            });
        }

        // ipsw.me lists newest first already; keep it stable regardless.
        firmwares.Sort((a, b) => Nullable.Compare(b.ReleaseDate, a.ReleaseDate));
        return new DeviceFirmwares
        {
            ProductType = productType,
            Name = dto.Name,
            ChipId = dto.Cpid,
            BoardId = dto.Bdid,
            Firmwares = firmwares,
        };
    }

    /// <summary>
    /// Only Apple's own servers (apple.com, cdn-apple.com). Builds before iOS 12 are on appldnld.apple.com, which serves them over
    /// HTTP only; downloads are checked against the SHA-256/SHA-1 from ipsw.me (fetched over HTTPS).
    /// </summary>
    internal static bool IsAppleDownload(Uri url)
        => (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            && (IsDomainOrSubdomain(url.Host, "apple.com") || IsDomainOrSubdomain(url.Host, "cdn-apple.com"));

    private static bool IsDomainOrSubdomain(string host, string domain)
        => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    internal sealed record DeviceDto(
        string? Name,
        string? Identifier,
        uint Cpid,
        uint Bdid,
        List<FirmwareDto>? Firmwares);

    internal sealed record FirmwareDto(
        string? Version,
        [property: JsonPropertyName("buildid")] string? BuildId,
        [property: JsonPropertyName("sha1sum")] string? Sha1Sum,
        [property: JsonPropertyName("sha256sum")] string? Sha256Sum,
        [property: JsonPropertyName("filesize")] long FileSize,
        string? Url,
        [property: JsonPropertyName("releasedate")] DateTimeOffset? ReleaseDate,
        bool Signed);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(IpswMeCatalog.DeviceDto))]
internal sealed partial class IpswMeJsonContext : JsonSerializerContext;
